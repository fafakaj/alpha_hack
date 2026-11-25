using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Domain.Lending;

public enum LoanAction
{
    /// <summary>Внести платёж.</summary>
    Pay,
    EarlyRepay,
    Restructure,

    /// <summary>Занять из лимита овердрафта.</summary>
    Draw,
    RequestTranche,

    /// <summary>Изменить план невыданных траншей: решает аналитик, вступает в силу после новой подписи клиента.</summary>
    ChangePlan,
    SignPlan,

    /// <summary>Решение по запросу нового графика — аналитик.</summary>
    DecideRestructuring,
    DecideTranche,
    DecidePlanChange,
    Reverse,

    /// <summary>Имитация времени на демо-стенде — аналитик.</summary>
    Advance,
}

/// <summary>Действие с причиной (F3). Чего роли не положено никогда — в списке нет; недоступное сейчас — есть, с причиной.</summary>
public sealed record AvailableAction(LoanAction Code, bool Allowed, string? ReasonCode = null, string? Reason = null);

/// <summary>Единственный реестр действий по кредиту: его отдаёт API и по нему же проверяются сами операции агрегата.</summary>
public static class ActionCatalog
{
    public static IReadOnlyList<AvailableAction> For(Loan loan, ActorRole role, bool timeTravel = false)
    {
        var actions = new List<AvailableAction>();
        void Add(LoanAction code, string? problem, string reasonCode = "NOT_NOW") => actions.Add(new(code, problem is null, problem is null ? null : reasonCode, problem));
        switch (role)
        {
            case ActorRole.Client:
                Add(LoanAction.Pay, loan.Status == LoanStatus.Closed ? "Кредит закрыт, платить нечего" : null, "CLOSED");
                if (!loan.IsRevolving) Add(LoanAction.EarlyRepay, loan.EarlyRepaymentProblem);
                if (loan.IsRevolving) Add(LoanAction.Draw, loan.DrawProblem);
                Add(LoanAction.Restructure, loan.RestructuringProblem);
                if (loan.Tranches.Count > 0)
                    Add(LoanAction.RequestTranche, loan.Tranches.FirstOrDefault(t => t.Status is TrancheStatus.Planned or TrancheStatus.NeedInfo) is null ? "Невыданных траншей нет" : null, "NO_TRANCHES");
                if (loan.Tranches.Count > 0)
                {
                    Add(LoanAction.ChangePlan, loan.PlanChangeProblem);
                    Add(LoanAction.SignPlan, loan.OpenPlanChange is { Status: PlanChangeStatus.AwaitingSignature } ? null : "Плана, который ждёт подписи, нет", "NOTHING_TO_SIGN");
                }
                break;
            case ActorRole.Underwriter:
                Add(LoanAction.DecideRestructuring, loan.OpenRestructuring is null ? "Запроса на новый график нет" : null, "NO_REQUEST");
                if (loan.Tranches.Count > 0) Add(LoanAction.DecideTranche, loan.Tranches.Any(t => t.Status == TrancheStatus.Requested) ? null : "Запроса на транш нет", "NO_REQUEST");
                if (loan.Tranches.Count > 0) Add(LoanAction.DecidePlanChange, loan.OpenPlanChange is { Status: PlanChangeStatus.Requested } ? null : "Запроса на изменение плана нет", "NO_REQUEST");
                Add(LoanAction.Reverse, loan.Operations.Any(o => loan.ReversalProblem(o) is null) ? null : "Платежей, которые можно сторнировать, нет", "NOTHING_TO_REVERSE");
                if (timeTravel) Add(LoanAction.Advance, loan.Status == LoanStatus.Closed ? "Кредит закрыт: двигать время незачем" : null, "CLOSED");
                break;
        }
        return actions;
    }
}
