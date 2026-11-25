using System.Globalization;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Lending;

public interface ILoanRepository
{
    Task<Loan?> FindAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<Loan>> ListByCompanyAsync(string companyInn, CancellationToken ct);

    /// <summary>Строки портфеля: сначала с самой долгой просрочкой. Без графиков и операций — их здесь не показывают.</summary>
    Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, int limit, CancellationToken ct);

    /// <summary>Портфель одним запросом: сколько кредитов и какой остаток по статусам и корзинам.</summary>
    Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct);

    /// <summary>false — кредит в это же время изменили: ничего не записано, загруженное забыто, читать и пробовать заново.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct);

    /// <summary>Поставить в очередь обработку дней до даты включительно.</summary>
    Task QueueDaysAsync(Guid loanId, LoanDays days, CancellationToken ct);
}

public sealed record LoanRow(Guid Id, long Number, string CompanyInn, ProductCode Product, LoanStatus Status, DateOnly OpenedOn, DateOnly BusinessDate,
    decimal ApprovedAmount, decimal PrincipalOutstanding, decimal PenaltyDue, int DaysPastDue);

public sealed record PortfolioCell(LoanStatus Status, DelayBucket Delay, int Count, decimal Principal, decimal OverdraftLimits);

/// <summary>До какой даты вести кредит и как платит клиент; в очереди — строкой «2026-12-25:PARTIAL».</summary>
public sealed record LoanDays(DateOnly Until, PaymentBehaviour Behaviour)
{
    public override string ToString() => $"{Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{Behaviour.ToString().ToUpperInvariant()}";

    public static LoanDays? Parse(string? step) =>
        step?.Split(':') is [var date, var name]
        && DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)
        && Enum.TryParse<PaymentBehaviour>(name, ignoreCase: true, out var behaviour)
            ? new LoanDays(until, behaviour)
            : null;
}

/// <summary>Кредит после выдачи: чтение, платёж клиента, имитация времени.</summary>
public sealed class LoanService(ILoanRepository loans, TimeProvider clock)
{
    private const int MaxAttempts = 5;

    public Task<IReadOnlyList<Loan>> ListByCompanyAsync(string inn, CancellationToken ct) => loans.ListByCompanyAsync(new Inn(inn).Value, ct);

    public Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, CancellationToken ct) => loans.ListAsync(status, delay, 200, ct);

    public Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct) => loans.PortfolioAsync(ct);

    public async Task<Loan> GetAsync(Guid id, CancellationToken ct) =>
        await loans.FindAsync(id, ct) ?? throw new NotFoundException($"Кредит {id} не найден");

    /// <summary>Чужой кредит неотличим от несуществующего.</summary>
    public async Task<Loan> GetOwnedAsync(string inn, Guid id, CancellationToken ct)
    {
        var loan = await GetAsync(id, ct);
        return loan.CompanyInn == new Inn(inn).Value ? loan : throw new NotFoundException($"Кредит {id} не найден");
    }

    /// <summary>Ключ обязателен: двойное нажатие не должно списать деньги дважды.</summary>
    public async Task<Loan> PayAsync(string inn, Guid id, decimal amount, string actor, string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 80)
            throw new DomainException("Передайте заголовок Idempotency-Key до 80 символов: по нему повтор не спишет деньги дважды");
        var owner = new LoanActor(actor, ActorRole.Client, new Inn(inn).Value);
        return await ChangeAsync(() => GetOwnedAsync(inn, id, ct),
            // Приставка: ключ клиента не совпадёт с ключом дня имитации
            loan => loan.Pay(amount, owner, clock.GetUtcNow(), "client:" + idempotencyKey), ct);
    }

    /// <summary>Сколько дней и месяцев вперёд; задаётся ровно одно.</summary>
    public async Task<LoanDays> AdvanceAsync(Guid id, int? days, int? months, PaymentBehaviour behaviour, CancellationToken ct)
    {
        if (days is null == months is null) throw new DomainException("Укажите либо days, либо months");
        if (days is < 1 or > LoanSimulation.MaxDays || months is < 1 or > 24) throw new DomainException("Вперёд — от 1 дня до 24 месяцев");
        var loan = await GetAsync(id, ct);
        if (loan.Status == LoanStatus.Closed) throw new DomainException("Кредит закрыт: двигать время незачем");
        var work = new LoanDays(days is { } d ? loan.BusinessDate.AddDays(d) : LoanSimulation.AfterMonths(loan, months!.Value), behaviour);
        await loans.QueueDaysAsync(id, work, ct);
        return work;
    }

    /// <returns>false — кредита уже нет.</returns>
    public async Task<bool> ProcessDaysAsync(Guid id, LoanDays days, CancellationToken ct)
    {
        if (await loans.FindAsync(id, ct) is null) return false;
        await ChangeAsync(() => GetAsync(id, ct), loan => LoanSimulation.Run(loan, days.Until, days.Behaviour, clock.GetUtcNow()), ct);
        return true;
    }

    private async Task<Loan> ChangeAsync(Func<Task<Loan>> load, Action<Loan> change, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var loan = await load();
            change(loan);
            if (await loans.TrySaveAsync(ct)) return loan;
        }
        throw new StaleVersionException("Кредит в это же время меняет другая операция. Повторите запрос");
    }
}

/// <summary>Обработка дней кредита из очереди. Идемпотентна: прошедший день второй раз не считается.</summary>
public sealed class LoanDayHandler(LoanService loans, ILogger<LoanDayHandler> logger) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.LoanDay;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        var days = LoanDays.Parse(work.Step) ?? throw new InvalidOperationException($"Непонятное задание по кредиту: {work.Step}");
        return await loans.ProcessDaysAsync(work.SubjectId, days, ct) ? StepResult.Finished : StepResult.Skipped;
    }

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        logger.LogError("Кредит {LoanId}: дни {Step} не обработаны, повторы исчерпаны", work.SubjectId, work.Step);
        return Task.CompletedTask;
    }
}
