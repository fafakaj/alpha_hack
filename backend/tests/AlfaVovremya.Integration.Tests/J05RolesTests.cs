using System.Text;
using AlfaVovremya.Api;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J5-R6: docs/roles.md собирается из кода — маршрутов с политиками и реестров действий. Обновить: UPDATE_DOCS=1 dotnet test.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J05RolesTests(PostgresFixture postgres)
{
    private static readonly string[] Columns = ["Без входа", "Клиент", "Агент", "Аналитик", "Менеджер", "Маркетинг"];

    private static readonly Dictionary<string, string[]> Policies = new()
    {
        ["Client"] = ["Клиент"],
        ["Agent"] = ["Агент"],
        ["SalesAgent"] = ["Агент"],
        [BackofficeAuth.Policy] = ["Аналитик"],
        [BackofficeAuth.FeedEditorPolicy] = ["Маркетинг"],
        [BackofficeAuth.StaffPolicy] = ["Аналитик", "Маркетинг"],
        [BackofficeAuth.AnyStaffPolicy] = ["Аналитик", "Менеджер", "Маркетинг"],
        [BackofficeAuth.OffersPolicy] = ["Аналитик", "Менеджер", "Маркетинг"],
        [BackofficeAuth.OfferActionsPolicy] = ["Аналитик", "Менеджер"],
    };

    private static readonly Dictionary<LoanAction, string> LoanTitles = new()
    {
        [LoanAction.Pay] = "Внести платёж", [LoanAction.EarlyRepay] = "Погасить досрочно", [LoanAction.Restructure] = "Попросить новый график", [LoanAction.Draw] = "Занять из лимита",
        [LoanAction.RequestTranche] = "Запросить транш", [LoanAction.DecideRestructuring] = "Решить по новому графику", [LoanAction.DecideTranche] = "Решить по траншу",
        [LoanAction.Reverse] = "Сторно платежа", [LoanAction.Advance] = "Имитация времени (демо)",
    };

    private static readonly Dictionary<ApplicationAction, string> AppTitles = new()
    {
        [ApplicationAction.ConfirmDraft] = "Подтвердить заявку агента", [ApplicationAction.AcceptOffer] = "Принять оферту", [ApplicationAction.Sign] = "Подписать", [ApplicationAction.UploadDocument] = "Загрузить документ",
        [ApplicationAction.Cancel] = "Отменить заявку", [ApplicationAction.EditDraft] = "Изменить черновик", [ApplicationAction.SendDraft] = "Отправить клиенту", [ApplicationAction.Decide] = "Решение по заявке", [ApplicationAction.RetryPipeline] = "Перезапустить проверку",
    };

    [Fact]
    public async Task J5_R6_roles_document_equals_the_code()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        _ = api.CreateClient();
        var text = new StringBuilder("# Роли и права\n\n> Файл собирает тест `J5_R6_roles_document_equals_the_code` из маршрутов API и реестров действий. Вручную не править: `UPDATE_DOCS=1 dotnet test --solution AlfaVovremya.slnx`.\n\n");
        text.Append("Чужую компанию клиент не откроет и со своей ролью: путь сверяется с токеном (403), чужой объект — 404. Права агента на клиента дополнительно проверяются по записи доступа в базе при каждом запросе.\n\n## Действия\n\n");
        Row(text, ["Действие", .. Columns]);
        text.Append('|').Append(string.Concat(Enumerable.Repeat("---|", Columns.Length + 1))).Append('\n');
        bool Has(ActorRole role, ApplicationAction a) => ApplicationActionCatalog.Of(role).Contains(a);
        foreach (var (action, title) in AppTitles)
            Row(text, [$"Заявка: {title}", "", Mark(Has(ActorRole.Client, action)), Mark(Has(ActorRole.Agent, action)), Mark(Has(ActorRole.Underwriter, action)), "", ""]);
        // Кредит, у которого возможно всё: овердрафт и обычный с траншами
        var loans = new[] { Sample(true), Sample(false) };
        bool HasLoan(ActorRole role, LoanAction a) => loans.Any(l => ActionCatalog.For(l, role, timeTravel: true).Any(x => x.Code == a));
        foreach (var (action, title) in LoanTitles)
            Row(text, [$"Кредит: {title}", "", Mark(HasLoan(ActorRole.Client, action)), Mark(HasLoan(ActorRole.Agent, action)), Mark(HasLoan(ActorRole.Underwriter, action)), "", ""]);

        text.Append("\n## Методы API\n\nБез отметки — 401 (нет входа) или 403 (другая роль).\n");
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true)
            .Select(e => (Tag: e.Metadata.GetMetadata<ITagsMetadata>()?.Tags.FirstOrDefault() ?? "Прочее", Method: e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods[0], Path: e.RoutePattern.RawText!["/api/v1".Length..], Roles: RolesOf(e)))
            .OrderBy(e => e.Tag, StringComparer.Ordinal).ThenBy(e => e.Path, StringComparer.Ordinal).ThenBy(e => e.Method, StringComparer.Ordinal).ToList();
        foreach (var group in endpoints.GroupBy(e => e.Tag))
        {
            text.Append($"\n### {group.Key}\n\n");
            Row(text, ["Метод", .. Columns]);
            text.Append('|').Append(string.Concat(Enumerable.Repeat("---|", Columns.Length + 1))).Append('\n');
            foreach (var e in group) Row(text, [$"`{e.Method} {e.Path}`", .. Columns.Select(c => Mark(e.Roles.Contains(c) || e.Roles.Contains("*")))]);
        }
        var path = Path.Combine(Root(), "docs", "roles.md");
        if (Environment.GetEnvironmentVariable("UPDATE_DOCS") == "1") await File.WriteAllTextAsync(path, text.ToString(), TestContext.Current.CancellationToken);
        Assert.Equal(text.ToString(), (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"));
    }

    private static string[] RolesOf(RouteEndpoint e)
    {
        if (e.Metadata.GetMetadata<IAllowAnonymous>() is not null) return ["*"];
        var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).OfType<string>().ToList();
        if (policies.Count == 0) return ["*"];
        // Несколько политик — нужны все сразу
        return [.. policies.Select(p => Policies.TryGetValue(p, out var roles) ? roles : throw new InvalidOperationException($"Неизвестная политика {p}: допишите её роли")).Aggregate((a, b) => [.. a.Intersect(b)])];
    }

    private static Loan Sample(bool overdraft) => Loan.Open(Guid.NewGuid(), "165552601875", overdraft ? AlfaVovremya.Domain.Products.ProductCode.Overdraft : AlfaVovremya.Domain.Products.ProductCode.Secured, null,
        new AlfaVovremya.Domain.Scoring.Offer(20_000_000, 60, 0.2m, 0, 0, Tranches: overdraft ? null : [new(1, 10_000_000, 0, "a"), new(2, 10_000_000, 3, "b")]), DateTimeOffset.UtcNow);

    private static string Mark(bool yes) => yes ? "✅" : "";

    private static void Row(StringBuilder text, IEnumerable<string> cells) => text.Append("| ").Append(string.Join(" | ", cells)).Append(" |\n");

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
