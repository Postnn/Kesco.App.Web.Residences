using System.ServiceModel;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Tree;

namespace Kesco.App.Web.Residences.Services;

/// <summary>Строковые операции V3.</summary>
[ServiceContract(Name = "srv", Namespace = "http://tempuri.org/")]
public interface IResidenceSoap
{
    /// <summary>Полный путь места.</summary>
    [OperationContract(Action = "http://tempuri.org/GetCaption")]
    Task<string> GetCaption(int id);

    /// <summary>Поиск с возвратом XML.</summary>
    [OperationContract(Action = "http://tempuri.org/Search")]
    Task<string> Search(string searchText, string searchParams);
}

/// <summary>Контекст сотрудника устанавливается до обращения к справочнику.</summary>
public sealed class ResidenceSoap(DbManager people, [FromKeyedServices("DS_user")] DbManager users,
    IHttpContextAccessor http, ILogger<ResidenceSoap> logger) : IResidenceSoap
{
    private async Task<string> Read(Func<ResidenceData, CancellationToken, Task<string>> action)
    {
        var context = http.HttpContext;
        if (context?.User.Identity?.IsAuthenticated != true) throw new FaultException("Доступ запрещён.");
        try
        {
            var ct = context.RequestAborted;
            var user = await Employee.GetCurrentWithRolesAsync(users, context.User.Identity.Name, ct);
            if (user is not { Id: > 0 }) throw new FaultException("Доступ запрещён.");
            return await action(new(people, users, user.Id), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not FaultException)
        {
            logger.LogWarning("Ошибка чтения SOAP {Type}, код {Code}", ex.GetType().Name,
                (ex as Microsoft.Data.SqlClient.SqlException)?.Number);
            throw new FaultException("Не удалось прочитать справочник.");
        }
    }

    /// <inheritdoc />
    public Task<string> GetCaption(int id) => Read((data, ct) => data.CaptionAsync(id, ct));
    /// <inheritdoc />
    public Task<string> Search(string searchText, string searchParams) =>
        Read((data, ct) => data.SearchAsync(searchText ?? "", searchParams ?? "", ct));
}
