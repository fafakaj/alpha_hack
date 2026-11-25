using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Lending;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Lending;

/// <summary>Ранние сигналы: собирает, что видно по счёту, и сводит сигналы кредита. Источник молчит — прежние сигналы остаются.</summary>
public sealed class LoanSignalService(
    ILoanRepository loans,
    ILoanApplicationRepository applications,
    IBorrowerDataGateway gateway,
    CashflowForecaster forecaster,
    TimeProvider clock,
    ILogger<LoanSignalService> logger)
{
    private const int MaxAttempts = 3;

    /// <returns>Кредит со свежими сигналами; null — кредита нет.</returns>
    public async Task<Loan?> RefreshAsync(Guid id, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var loan = await loans.FindAsync(id, ct);
            if (loan is null) return null;
            SignalInputs inputs;
            try
            {
                inputs = await InputsAsync(loan, ct);
            }
            catch (ExternalSourceUnavailableException ex)
            {
                logger.LogWarning("Сигналы кредита {LoanId}: {Reason}, счёт не виден", id, ex.Message);
                return loan;
            }
            // Сигнал — подсказка, а не операция: если кредит меняют прямо сейчас, уступаем и считаем заново
            if (!loan.SyncSignals(LoanSignalRules.Evaluate(loan, inputs), clock.GetUtcNow()) || await loans.TrySaveAsync(ct)) return loan;
        }
        return await loans.FindAsync(id, ct);
    }

    /// <summary>Пересчитать сигналы всех кредитов компании: поступления изменились.</summary>
    public async Task<int> RefreshCompanyAsync(string inn, CancellationToken ct)
    {
        var ids = (await loans.ListByCompanyAsync(inn, ct)).Where(l => l.Status != LoanStatus.Closed).Select(l => l.Id).ToList();
        foreach (var id in ids) await RefreshAsync(id, ct);
        return ids.Count;
    }

    private async Task<SignalInputs> InputsAsync(Loan loan, CancellationToken ct)
    {
        if (loan.Status == LoanStatus.Closed) return new SignalInputs();
        var account = await gateway.GetAccountProfileAsync(loan.CompanyInn, ct);
        if (!account.HasStatements) return new SignalInputs();
        var registration = await gateway.FindRegistrationAsync(loan.CompanyInn, ct);
        if (registration is null) return new SignalInputs();
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var flows = (await loans.ListByCompanyAsync(loan.CompanyInn, ct)).Select(l => LoanCashflow.Of(l, today)).ToList();
        var forecast = forecaster.Build(registration.Inn, registration.Industry, account, today, flows);

        decimal? afterPayment = null;
        if (loan.CurrentSchedule.FirstOrDefault(i => !i.IsDue(loan.BusinessDate) && !i.IsPaid) is { } next)
        {
            // Дата кредита на демо может уйти вперёд: в прогнозе — столько же дней от сегодня
            var day = today.AddDays(next.DueOn.DayNumber - Math.Max(loan.BusinessDate.DayNumber, today.DayNumber));
            afterPayment = forecast.Forecast.FirstOrDefault(p => p.Date == day)?.Balance;
        }
        var atIssue = (await applications.FindAsync(loan.ApplicationId, ct))?.Snapshot?.Account;
        decimal? turnover = atIssue is { AvgDailyIncome: > 0, HasStatements: true } ? account.AvgDailyIncome * account.RecentIncomeFactor / atIssue.AvgDailyIncome : null;
        return new SignalInputs(account.RecentIncomeFactor, turnover, afterPayment);
    }
}
