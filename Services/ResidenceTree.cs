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
    private HashSet<string> _expanded;
    private bool _followup;
    private int _revision;
    internal HashSet<int>? Matches;
    internal int Count;
    internal int? InitialSelection;
    internal bool Failed;
    internal bool Loading;
    internal Func<IReadOnlySet<string>?>? Expanded { get; init; }
    private readonly SemaphoreSlim _writes = new(1,1);

    internal ResidenceTree(ResidenceData data, Residence[] rows, int clid, bool fixedTemplate,
        int[] expanded, Func<Task> changed)
    {
        Rows = rows.ToDictionary(x => x.Id);
        _children = rows.ToLookup(x => x.Parent is int parent && Rows.ContainsKey(parent) ? parent : 0);
        _data = data;
        _changed = changed;
        _clid = clid;
        _fixed = fixedTemplate;
        _expanded = Paths(expanded).Select(x => x.ToString()).ToHashSet();
    }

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
    public Task<ClayTreeState?> LoadAsync(string treeId, CancellationToken ct = default) =>
        Task.FromResult<ClayTreeState?>(Matches == null ? new()
        {
            ExpandedIds = InitialSelection is int id
                ? [.._expanded, ..Paths([id]).Where(key => key != id).Select(key => key.ToString())] : [.._expanded],
            SelectedIds = InitialSelection is int selected ? [selected.ToString()] : []
        } : null);

    /// <inheritdoc />
    public async Task SaveAsync(string treeId, ClayTreeState state, CancellationToken ct = default)
    {
        if (_fixed || Loading || Matches != null || Expanded?.Invoke() is not { } current) return;
        var ids = current.ToHashSet();
        await _writes.WaitAsync(ct);
        try
        {
            if (Expanded?.Invoke() == null || _expanded.SetEquals(ids)) return;
            await _data.SaveAsync(_clid, ids.Count == 0 ? " " : string.Join(",", ids.Order()));
            _expanded = ids;
        }
        catch (Microsoft.Data.SqlClient.SqlException) { /* ClayErrorBar */ }
        finally { _writes.Release(); }
    }
}
