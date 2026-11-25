using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Autonomy;

/// <summary>Действия, которые ИИ может предложить. Согласий, подтверждения, оферты, подписи, решения, выдачи и запроса доступа здесь нет и быть не может.</summary>
public enum AiTool
{
    /// <summary>Ответить по данным.</summary>
    Answer,

    /// <summary>Подсказать, что подготовить.</summary>
    Hint,

    /// <summary>Предложить условия черновика.</summary>
    ProposeTerms,

    /// <summary>Создать черновик из предложенных условий.</summary>
    CreateDraft,

    /// <summary>Повторить проверки черновика.</summary>
    RetryChecks,
}

/// <summary>
/// Уровни автономии: 0 — отвечает, 1 — подсказывает, 2 — готовит условия, 3 — выполняет после подтверждения человеком.
/// Уровень 4 (сам в лимите) — только описан: условия допуска в docs/agents.md.
/// </summary>
public static class AutonomyPolicy
{
    public const int MaxImplemented = 3;

    private static readonly IReadOnlyDictionary<(ActorRole, AiTool), int> Levels = new Dictionary<(ActorRole, AiTool), int>
    {
        [(ActorRole.Client, AiTool.Answer)] = 0,
        [(ActorRole.Client, AiTool.Hint)] = 1,
        [(ActorRole.Agent, AiTool.Answer)] = 0,
        [(ActorRole.Agent, AiTool.Hint)] = 1,
        [(ActorRole.Agent, AiTool.ProposeTerms)] = 2,
        [(ActorRole.Agent, AiTool.CreateDraft)] = 3,
        [(ActorRole.Agent, AiTool.RetryChecks)] = 3,
        [(ActorRole.Underwriter, AiTool.Answer)] = 0,
        [(ActorRole.Underwriter, AiTool.Hint)] = 1,
    };

    /// <summary>Уровень инструмента для роли; null — этой роли он не положен. Имя приходит от модели: неизвестное — не положено.</summary>
    public static int? LevelOf(ActorRole role, string tool) =>
        Enum.TryParse<AiTool>(tool, out var known) && Enum.IsDefined(known) && !int.TryParse(tool, out _) && Levels.TryGetValue((role, known), out var level) ? level : null;

    /// <summary>Проверка на сервере до выполнения: инструмент положен роли и не выше выключателя.</summary>
    public static int Ensure(ActorRole role, string tool, int maxAutonomy)
    {
        var level = LevelOf(role, tool) ?? throw new DomainException("ИИ не может выполнить это действие");
        return level <= Math.Min(maxAutonomy, MaxImplemented) ? level : throw new DomainException($"Действия ИИ уровня {level} выключены");
    }
}

public enum AiActionStatus
{
    Proposed,
    Confirmed,
    Rejected,
    RolledBack,
}

/// <summary>Журнал автономии: что предложил ИИ и что решил человек.</summary>
public sealed class AiAction
{
    private AiAction() => (ActorId, Request, Tool, Input) = ("", "", "", ""); // для EF Core

    public AiAction(ActorRole role, string actorId, string companyInn, string request, string tool, int level, string input, string? model, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        (Role, ActorId, CompanyInn, Request, Tool, Level, Input, Model, At) = (role, actorId, companyInn, request.Length > 500 ? request[..500] : request, tool, level, input, model, now);
    }

    public Guid Id { get; private set; }
    public DateTimeOffset At { get; private set; }
    public ActorRole Role { get; private set; }
    public string ActorId { get; private set; }
    public string CompanyInn { get; private set; } = "";
    public string Request { get; private set; }
    public string Tool { get; private set; }
    public int Level { get; private set; }

    /// <summary>Предложенные условия — JSON; при подтверждении берётся ровно он, а не присланное заново.</summary>
    public string Input { get; private set; }
    public string? Model { get; private set; }
    public AiActionStatus Status { get; private set; } = AiActionStatus.Proposed;
    public string? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public Guid? ResultId { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? UndoneAt { get; private set; }

    public void Confirm(string by, Guid? result, DateTimeOffset now)
    {
        if (Status != AiActionStatus.Proposed) throw new DomainException("Это предложение уже решено");
        (Status, DecidedBy, DecidedAt, ResultId) = (AiActionStatus.Confirmed, by, now, result);
        ConfirmedAt = now;
        Level = 3;
    }

    public void Reject(string by, DateTimeOffset now)
    {
        if (Status != AiActionStatus.Proposed) throw new DomainException("Это предложение уже решено");
        (Status, DecidedBy, DecidedAt) = (AiActionStatus.Rejected, by, now);
    }

    public void RollBack(DateTimeOffset now)
    {
        if (Status != AiActionStatus.Confirmed) throw new DomainException("Откатывать нечего");
        (Status, DecidedAt) = (AiActionStatus.RolledBack, now);
        UndoneAt = now;
    }
}
