using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Web.Controls.Services;

namespace Kesco.App.Web.Residences.Services;

/// <summary>Параметры одного вызова справочника.</summary>
public sealed record ResidenceEntry(int Clid, int Mode, string? Request, bool Items, bool Mvc,
    int[] Selected, string? Template, string? Fallback, string Search)
{
    /// <summary>Отделяет адресный вызов от просмотра и прежних каналов.</summary>
    public static ResidenceEntry Parse(Uri address, IConfiguration config)
    {
        var query = ClayPageQuery.Parse(address, "clid", "return", "requestId", "returnOrigin", "returnAck",
            "returnFormat", "mvc", "callbackUrl", "control", "callbackKey", "selectedid", "selectedids",
            "ResidenceTreeTempl", "_ResidenceTreeTempl", "search", "residencesrchmode");
        string? Read(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
        var mode = Read("return") ?? "0";
        var request = Read("requestId");
        bool clay = request != null || Read("returnOrigin") != null || Read("returnAck") != null;
        bool mvc = new[] { "mvc", "callbackUrl", "control", "callbackKey" }.Any(query.ContainsKey);
        if (!int.TryParse(Read("clid") ?? "0", System.Globalization.NumberStyles.None, null, out var clid)
            || mode is not ("0" or "1" or "2" or "3")
            || Read("selectedid") != null && Read("selectedids") != null
            || Read("returnFormat") is not (null or "items" or "ids")
            || Read("returnFormat") != null && !clay || mode == "0" && (clay || mvc)
            || mvc && (clay || Read("mvc") is not (null or "1" or "4") ||
                string.IsNullOrWhiteSpace(Read("callbackUrl")) || string.IsNullOrWhiteSpace(Read("control")))
            || clay && (mode == "3" || Read("returnAck") is not (null or "1") ||
                !Guid.TryParseExact(request, "N", out _) ||
                !ClayReturnOrigins.Allows(address, Read("returnOrigin"), ClayReturnOrigins.For(config, "Residences"))))
            throw new FormatException("Неверные параметры открытия справочника.");
        return new(clid, int.Parse(mode), request, Read("returnFormat") == "items", mvc,
            BranchChoice.Codes(Read("selectedid") ?? Read("selectedids")), Read("ResidenceTreeTempl"),
            Read("_ResidenceTreeTempl"), Read("search") ?? "");
    }
}
