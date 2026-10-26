using System.Text;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>Выписка клиента другого банка: разбор 1С/CSV, защита от чужих и подправленных файлов, DSCR по фактическому потоку.</summary>
public class StatementTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly FakeDocumentStore _store = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;
    private readonly StatementParser _parser = new();

    public StatementTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), _clock, _store);
        _pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
    }

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    private byte[] RetailStatement() => DemoStatement.Build(SeedPersonas.Get("retail").Registration, SeedPersonas.Get("retail").Account, Today);

    private static string Win1251(byte[] content)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1251).GetString(content);
    }

    private static byte[] ToWin1251(string text) => Encoding.GetEncoding(1251).GetBytes(text);

    private async Task<LoanApplication> RetailWaitingForStatementAsync(decimal amount = 1_000_000)
    {
        var app = await _service.SubmitAsync(
            SeedPersonas.Get("retail").Inn,
            new SubmitApplicationCommand(ProductCode.Express, amount, 24, "Закупка товара", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
        return app;
    }

    private async Task RunPipelineAsync(Guid id)
    {
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
    }

    [Fact]
    public void Client_bank_export_is_parsed_with_totals_and_recurring_payments()
    {
        var persona = SeedPersonas.Get("retail");
        var summary = _parser.Parse(RetailStatement(), persona.Inn);

        Assert.Equal(StatementFormat.ClientBankExchange, summary.Format);
        Assert.True(summary.Days >= StatementSummary.MinDays);
        Assert.Equal(DemoStatement.Months, summary.MonthlyInflow.Count);
        Assert.Equal(summary.OpeningBalance + summary.TotalInflow - summary.TotalOutflow, summary.ClosingBalance);
        // Все регулярные платежи персоны найдены в выписке по получателю и дню месяца
        foreach (var payment in persona.Account.Recurring)
            Assert.Contains(summary.Recurring, r => r.Name.StartsWith(payment.Name, StringComparison.Ordinal) && r.DayOfMonth == payment.DayOfMonth);
        Assert.Equal(64, summary.Sha256.Length);
    }

    [Fact]
    public async Task Statement_unlocks_the_application_and_dscr_uses_the_account_flow()
    {
        var app = await RetailWaitingForStatementAsync();
        await _service.UploadDocumentAsync(app.Id, new UploadedFile("kl_to_1c.txt", "text/plain", RetailStatement()), "Клиент", CancellationToken.None);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Approved, app.Status);
        var statement = app.ParsedStatement!;
        Assert.True(app.ScoringBorrower!.Account.HasStatements);
        // Поток для DSCR не больше фактического потока по выписке (берётся меньшая из оценок: отрасль и счёт)
        var payment = CreditPolicy.DebtService(ProductCatalog.Get(ProductCode.Express), app.Request, app.Amount, app.TermMonths);
        Assert.True(app.Decision!.Dscr <= (double)(statement.MonthlyCfads / payment) + 0.05);
        Assert.True(_store.Contains(app.Documents.Single().Id));
    }

    [Fact]
    public async Task Pdf_statement_is_rejected_with_a_clear_way_forward()
    {
        var app = await RetailWaitingForStatementAsync();
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            _service.UploadDocumentAsync(app.Id, new UploadedFile("Выписка за 6 мес.pdf", "application/pdf", "%PDF-1.7 demo"u8.ToArray()), "Клиент", CancellationToken.None));
        Assert.Contains("1С", error.Message);
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
    }

    [Fact]
    public async Task Five_byte_text_file_no_longer_passes_as_a_statement()
    {
        var app = await RetailWaitingForStatementAsync();
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.UploadDocumentAsync(app.Id, new UploadedFile("выписка.txt", "text/plain", "hello"u8.ToArray()), "Клиент", CancellationToken.None));
    }

    [Fact]
    public void Statement_of_another_company_is_rejected()
    {
        var error = Assert.Throws<DomainException>(() => _parser.Parse(RetailStatement(), SeedPersonas.Get("coffee").Inn));
        Assert.Contains("другой компании", error.Message);
    }

    [Fact]
    public void Edited_totals_are_detected()
    {
        var text = Win1251(RetailStatement());
        var line = text.Split("\r\n").First(l => l.StartsWith("ВсегоПоступило=", StringComparison.Ordinal));
        var tampered = text.Replace(line, "ВсегоПоступило=99999999.00");
        Assert.Throws<DomainException>(() => _parser.Parse(ToWin1251(tampered), SeedPersonas.Get("retail").Inn));
    }

    [Fact]
    public void Short_period_is_not_enough()
    {
        var inn = SeedPersonas.Get("retail").Inn;
        var csv = CsvHead(inn, 0, 60_000) + "Дата;Приход;Расход;Контрагент;ИНН;Назначение\n01.09.2026;150000;;Покупатели;;Выручка\n15.09.2026;;90000;ООО Аренда;7701000001;Аренда\n";
        var error = Assert.Throws<DomainException>(() => _parser.Parse(Encoding.UTF8.GetBytes(csv), inn));
        Assert.Contains("3 месяца", error.Message);
    }

    private const string CsvAccount = "40802810400000012345";

    private static string CsvHead(string inn, decimal opening, decimal closing, string account = CsvAccount) =>
        $"ИНН;{inn}\r\nСчёт;{account}\r\nВходящий остаток;{opening:0.00}\r\nИсходящий остаток;{closing:0.00}\r\n";

    /// <summary>Полгода выручки по 40 тыс. в день и зарплата 5-го числа; шапку банка задаёт тест.</summary>
    private static (List<string> Lines, decimal Net) CsvOperations()
    {
        var lines = new List<string> { "Дата;Приход;Расход;Контрагент;ИНН;Назначение" };
        var net = 0m;
        for (var day = new DateOnly(2026, 4, 1); day <= new DateOnly(2026, 9, 30); day = day.AddDays(1))
        {
            lines.Add($"{day:dd.MM.yyyy};40000,00;;Покупатели;;Выручка");
            net += 40_000;
            if (day.Day == 5)
            {
                lines.Add($"{day:dd.MM.yyyy};;300 000,00;Сотрудники;;Зарплата за месяц");
                net -= 300_000;
            }
        }
        return (lines, net);
    }

    [Fact]
    public void Csv_export_is_parsed()
    {
        var inn = SeedPersonas.Get("retail").Inn;
        var (lines, net) = CsvOperations();
        var summary = _parser.Parse(Encoding.UTF8.GetBytes(CsvHead(inn, 100_000, 100_000 + net) + string.Join("\r\n", lines)), inn);

        Assert.Equal(StatementFormat.Csv, summary.Format);
        Assert.Equal(CsvAccount, summary.Account);
        Assert.Equal(183 * 40_000m, summary.TotalInflow);
        Assert.Equal(6 * 300_000m, summary.TotalOutflow);
        Assert.Contains(summary.Recurring, r => r.DayOfMonth == 5 && Math.Abs(r.MonthlyAmount - 300_000m * 6 / summary.Months) < 1);
    }

    [Fact]
    public void Own_account_transfers_and_loans_are_not_revenue()
    {
        var inn = SeedPersonas.Get("retail").Inn;
        var (lines, net) = CsvOperations();
        // «Накачать» выписку: перевести себе деньги с другого своего счёта и взять кредит
        lines.Add($"10.06.2026;2000000,00;;ИП Ковалёв, счёт в другом банке;{inn};Перевод собственных средств");
        lines.Add("15.06.2026;3000000,00;;ПАО Банк;7707083893;Выдача кредита по договору №12");
        var summary = _parser.Parse(Encoding.UTF8.GetBytes(CsvHead(inn, 0, net + 5_000_000) + string.Join("\r\n", lines)), inn);

        Assert.Equal(183 * 40_000m, summary.TotalInflow);
        Assert.Equal(5_000_000m, summary.NonRevenueInflow);
        Assert.Equal(net + 5_000_000, summary.ClosingBalance); // остатки сверены по всем операциям
    }

    [Fact]
    public void Transfer_from_loan_account_is_not_revenue_in_1c_statement()
    {
        var inn = SeedPersonas.Get("retail").Inn;
        var original = _parser.Parse(RetailStatement(), inn);
        var text = Win1251(RetailStatement());
        // Деньги пришли со ссудного счёта 45207… — это выдача кредита, даже если в назначении нет слова «кредит»
        var document = "СекцияДокумент=Платежное поручение\r\nНомер=9001\r\nДата=15.06.2026\r\nСумма=1500000.00\r\n"
            + "ПлательщикСчет=45207810900000000001\r\nПлательщикИНН=7707083893\r\nПлательщик1=ПАО Банк\r\n"
            + $"ПолучательСчет={original.Account}\r\nПолучательИНН={inn}\r\nПолучатель1=ИП Ковалёв\r\nДатаПоступило=15.06.2026\r\n"
            + "НазначениеПлатежа=Перечисление денежных средств по договору\r\nКонецДокумента\r\n";
        text = text.Replace("КонецФайла", document + "КонецФайла")
            .Replace($"ВсегоПоступило={original.TotalInflow:0.00}".Replace(',', '.'), $"ВсегоПоступило={original.TotalInflow + 1_500_000:0.00}".Replace(',', '.'))
            .Replace($"КонечныйОстаток={original.ClosingBalance:0.00}".Replace(',', '.'), $"КонечныйОстаток={original.ClosingBalance + 1_500_000:0.00}".Replace(',', '.'));

        var summary = _parser.Parse(ToWin1251(text), inn);

        Assert.Equal(original.TotalInflow, summary.TotalInflow);
        Assert.Equal(1_500_000m, summary.NonRevenueInflow);
    }

    [Fact]
    public void Statement_older_than_45_days_is_refused()
    {
        var inn = SeedPersonas.Get("retail").Inn;
        var to = _parser.Parse(RetailStatement(), inn).To;

        Assert.Equal(to, _parser.Parse(RetailStatement(), inn, to.AddDays(StatementParser.MaxAgeDays)).To);
        var error = Assert.Throws<DomainException>(() => _parser.Parse(RetailStatement(), inn, to.AddDays(StatementParser.MaxAgeDays + 1)));
        Assert.Contains("нужна свежая", error.Message);
    }

    [Fact]
    public void Homemade_csv_without_bank_header_is_refused()
    {
        var (lines, _) = CsvOperations();
        var error = Assert.Throws<DomainException>(() => _parser.Parse(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)), SeedPersonas.Get("retail").Inn));
        Assert.Contains("нет шапки банка", error.Message);
    }

    [Fact]
    public void Csv_of_another_company_is_refused()
    {
        var (lines, net) = CsvOperations();
        var csv = CsvHead(SeedPersonas.Get("coffee").Inn, 0, net) + string.Join("\r\n", lines);
        var error = Assert.Throws<DomainException>(() => _parser.Parse(Encoding.UTF8.GetBytes(csv), SeedPersonas.Get("retail").Inn));
        Assert.Contains("другой компании", error.Message);
    }

    [Fact]
    public void Csv_with_balances_that_do_not_reconcile_is_refused()
    {
        // Приписали выручку в таблицу, а остатки взяли из настоящей выписки
        var inn = SeedPersonas.Get("retail").Inn;
        var (lines, net) = CsvOperations();
        lines.Add("30.09.2026;5000000,00;;Покупатели;;Выручка");
        var error = Assert.Throws<DomainException>(() => _parser.Parse(Encoding.UTF8.GetBytes(CsvHead(inn, 0, net) + string.Join("\r\n", lines)), inn));
        Assert.Contains("Остатки выписки не сходятся", error.Message);
    }

    [Fact]
    public void Statement_profile_reproduces_the_account_flow()
    {
        var summary = _parser.Parse(RetailStatement(), SeedPersonas.Get("retail").Inn);
        var profile = summary.ToAccountProfile();
        // Поток по профилю из выписки совпадает с потоком выписки (с точностью до сезонности месяцев вне периода):
        // прогноз и DSCR видят одни и те же деньги
        var byProfile = DebtCapacity.MonthlyCfadsByAccount(profile, 0);
        Assert.InRange(byProfile, summary.MonthlyCfads - summary.AvgMonthlyInflow * 0.1m, summary.MonthlyCfads + summary.AvgMonthlyInflow * 0.1m);
    }

    [Fact]
    public async Task Double_amount_does_not_pass_on_the_statement_flow()
    {
        var app = await RetailWaitingForStatementAsync(2_000_000);
        await _service.UploadDocumentAsync(app.Id, new UploadedFile("kl_to_1c.txt", "text/plain", RetailStatement()), "Клиент", CancellationToken.None);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
        Assert.True(app.Decision!.Offer!.Amount < 2_000_000);
    }
}
