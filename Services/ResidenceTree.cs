using System.Globalization;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Web.Controls.Components.Tree.DataSources;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Clayzor.Lib.Web.Controls.Components.Tree.State;
using Dapper;

namespace Kesco.App.Web.Residences.Services;

/// <summary>Уровни одного доступного снимка. Отметки не входят в состояние раскрытия.</summary>
internal sealed class ResidenceTree : IClayTreeDataSource, IClayTreeStateStore
{
    internal Dictionary<int, Residence> Rows;
    private ILookup<int, Residence> _children;
    private readonly ResidenceData _data;
    private readonly Func<Task> _changed;
    private readonly int _clid;
    private readonly bool _fixed;
    private ClayTreeState _initial;
    private HashSet<int> _expanded;
    private bool _followup;
    private int _revision;
    internal HashSet<int>? Matches;
    internal int Count;
    internal int? InitialSelection;
    internal bool Failed;
    internal bool Loading;
    internal Func<IReadOnlySet<string>?>? Expanded { get; init; }
    internal Func<IReadOnlySet<string>?>? Selected { get; init; }
    private readonly SemaphoreSlim _writes = new(1, 1);
    private string? _last;

    internal ResidenceTree(ResidenceData data, Residence[] rows, int clid, bool fixedTemplate,
        ClayTreeState initial, Func<Task> changed)
    {
        Rows = rows.ToDictionary(x => x.Id);
        _children = rows.ToLookup(x => x.Parent is int parent && Rows.ContainsKey(parent) ? parent : 0);
        _data = data;
        _changed = changed;
        _clid = clid;
        _fixed = fixedTemplate;
        _expanded = Paths(Ids(initial.ExpandedIds));
        if (initial.SelectedIds.FirstOrDefault() is not string selected ||
            !int.TryParse(selected, NumberStyles.None, CultureInfo.InvariantCulture, out var selectedId) || !Rows.ContainsKey(selectedId))
            initial.SelectedIds = [];
        initial.ExpandedIds = _expanded.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        _initial = initial;
        _last = Encode(initial);
    }

    private static IEnumerable<int> Ids(IEnumerable<string>? ids) => ids is null ? [] : ids
        .Select(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
        .Where(x => x > 0);

    private HashSet<int> Paths(IEnumerable<int> ids)
    {
        HashSet<int> result = [];
        foreach (var id in ids)
        {
            var next = id;
            while (Rows.TryGetValue(next, out var item) && result.Add(next) && item.Parent is int parent)
                next = parent;
        }
        return result;
    }

    internal static ClayTreeState Parse(string? value)
    {
        var result = new ClayTreeState();
        if (string.IsNullOrWhiteSpace(value)) return result;
        var parts = value.Split('|', 2);
        result.ExpandedIds = BranchChoice.Codes(parts[0]).Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
            result.SelectedIds = BranchChoice.Codes(parts[1]).Take(1)
                .Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        return result;
    }

    internal static string Encode(ClayTreeState state)
    {
        var open = Ids(state.ExpandedIds).Distinct().Order().ToList();
        var selected = Ids(state.SelectedIds).Cast<int?>().FirstOrDefault();
        string Build() => string.Join(',', open) + (selected.HasValue ? "|" + selected.Value : "");
        while (Build().Length > 1000 && open.Count > 0) open.RemoveAt(open.Count - 1);
        return Build();
    }

    private ClayTreeNode Map(Residence row, ClayTreeNode? parent, bool branch = false) => new()
    {
        Id = row.Id.ToString(), RawId = row.Id, Text = row.Name, Parent = parent,
        ParentId = row.Parent is int id && Rows.ContainsKey(id) ? id : null,
        Level = (parent?.Level ?? -1) + 1, Left = row.L, Right = row.R,
        HasChildren = _children.Contains(row.Id), IsMatch = Matches?.Contains(row.Id) ?? true,
        HasMatchChildren = branch, IsLoaded = branch, IsExpanded = branch
    };

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadLevelAsync(ClayTreeLoadRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Parent == null)
        {
            if (_followup) { _followup = false; return new([]); }
            _revision++;
            Loading = false;
            Failed = false;
            Matches = null;
            await _changed();
        }
        return new(_children[(int?)request.Parent?.RawId ?? 0].Select(x => Map(x, request.Parent)).ToArray());
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadFilteredAsync(string whereClause, DynamicParameters dp, int max,
        CancellationToken ct = default)
    {
        var generation = ++_revision;
        Loading = true;
        try
        {
            var snapshot = (await _data.MatchesAsync(whereClause, dp, ct)).ToArray();
            ct.ThrowIfCancellationRequested();
            if (generation != _revision) return new([]);
            Failed = false;
            Rows = snapshot.ToDictionary(x => x.Id);
            _children = snapshot.ToLookup(x => x.Parent is int parent && Rows.ContainsKey(parent) ? parent : 0);
            var ids = snapshot.Where(x => x.Matched).Select(x => x.Id).ToArray();
            Count = ids.Length;
            Matches = ids.Take(100).ToHashSet();
            var paths = Paths(Matches);
            var parents = paths.Select(x => Rows[x].Parent).ToHashSet();
            _followup = true;
            return new(Rows.Values.Where(x => paths.Contains(x.Id)).Select(x => Map(x, null, parents.Contains(x.Id))).ToArray());
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            if (generation == _revision) { Failed = true; Matches = null; Count = -1; _followup = false; }
            return new([], "Поиск не выполнен. Обновите дерево.");
        }
        finally { if (generation == _revision) { Loading = false; await _changed(); } }
    }

    /// <inheritdoc />
    public Task<ClayTreeState?> LoadAsync(string treeId, CancellationToken ct = default)
    {
        if (Matches != null) return Task.FromResult<ClayTreeState?>(null);
        var liveOpen = Expanded?.Invoke();
        var liveSelected = Selected?.Invoke();
        var selected = InitialSelection.HasValue ? InitialSelection.Value.ToString(CultureInfo.InvariantCulture)
            : liveSelected is { Count: > 0 } ? liveSelected.FirstOrDefault() : _initial.SelectedIds.FirstOrDefault();
        var open = Paths(Ids(liveOpen is { Count: > 0 } ? liveOpen : _initial.ExpandedIds));
        if (selected != null && int.TryParse(selected, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && Rows.ContainsKey(id))
        {
            if (InitialSelection.HasValue) open.UnionWith(Paths([id]).Where(key => key != id));
        }
        else
            selected = null;
        return Task.FromResult<ClayTreeState?>(new ClayTreeState
        {
            ExpandedIds = open.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet(),
            SelectedIds = selected == null ? [] : [selected]
        });
    }

    /// <inheritdoc />
    public async Task SaveAsync(string treeId, ClayTreeState state, CancellationToken ct = default)
    {
        if (_fixed || Loading || Matches != null || Expanded?.Invoke() is not { } current) return;
        var open = Paths(Ids(current)).Select(x => x.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        var selected = state.SelectedIds.FirstOrDefault();
        if (selected == null || !int.TryParse(selected, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !Rows.ContainsKey(id))
            selected = null;
        var next = new ClayTreeState { ExpandedIds = open, SelectedIds = selected == null ? [] : [selected] };
        var value = Encode(next);
        await _writes.WaitAsync(ct);
        try
        {
            if (value == _last) return;
            await _data.SaveAsync(_clid, value.Length == 0 ? " " : value);
            _initial = Parse(value);
            _expanded = Paths(Ids(_initial.ExpandedIds));
            _last = value;
        }
        catch (Microsoft.Data.SqlClient.SqlException) { /* ClayErrorBar */ }
        finally { _writes.Release(); }
    }
}
