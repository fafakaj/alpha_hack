using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Pipeline;

public enum StepResult
{
    /// <summary>Шаг выполнен, заявка ждёт следующего шага конвейера.</summary>
    Advanced,

    /// <summary>Заявка вышла из автоматической части (решение, запрос документов, выдача).</summary>
    Finished,

    /// <summary>Внешний источник недоступен — повторить позже.</summary>
    RetryLater,

    /// <summary>Заявка уже не в автоматическом статусе (например, клиент отменил).</summary>
    Skipped,
}

/// <summary>
/// Выполняет один шаг конвейера для заявки. Вызывается worker-ом по сообщению из outbox.
/// Каждый шаг идемпотентен: повторная обработка того же сообщения смотрит на текущий статус.
/// Внешние вызовы идут без открытой транзакции; результат сохраняется короткой транзакцией с проверкой версии (xmin).
/// </summary>
public sealed class PipelineProcessor(
    ILoanApplicationRepository repository,
    IBorrowerDataGateway gateway,
    DecisionEngine engine,
    TimeProvider clock,
    ILogger<PipelineProcessor> logger,
    ILoanRepository? loans = null)
{
    /// <param name="expectedStatus">
    /// Статус, для которого записано сообщение. Если заявка уже в другом статусе (сообщение обработали,
    /// а аренда истекла до отметки), шаг не повторяется.
    /// </param>
    public async Task<StepResult> AdvanceAsync(Guid applicationId, CancellationToken ct, ApplicationStatus? expectedStatus = null)
    {
        var application = await repository.FindAsync(applicationId, ct);
        if (application is null || !application.IsInPipeline) return StepResult.Skipped;
        if (expectedStatus is { } expected && application.Status != expected) return StepResult.Skipped;

        var now = clock.GetUtcNow();
        switch (application.Status)
        {
            case ApplicationStatus.Submitted:
                application.StartValidation(now);
                break;

            case ApplicationStatus.Validation:
                try
                {
                    var account = await gateway.GetAccountProfileAsync(application.CompanyInn, ct);
                    application.CompleteValidation(account, now);
                }
                catch (ExternalSourceUnavailableException ex)
                {
                    // Как и на обогащении: повтор с backoff, после Pipeline:MaxAttempts — в список «требуют внимания» аналитика
                    logger.LogWarning("Заявка {ApplicationId}: {Source} недоступен на проверке данных", application.Id, ex.SourceName);
                    return StepResult.RetryLater;
                }
                break;

            case ApplicationStatus.Enrichment:
                // Повтор после сбоя запрашивает только источники, которые ещё не ответили: успешный запрос в БКИ не повторяется
                var collection = await gateway.CollectMissingAsync(application.CompanyInn, application.PartialSnapshot ?? PartialSnapshot.Empty, BureauRequestKind.Full, ct);
                if (collection.Unavailable.Count > 0)
                {
                    logger.LogWarning("Заявка {ApplicationId}: недоступны {Sources}, попытка {Attempt}", application.Id, string.Join(", ", collection.Unavailable), application.EnrichmentAttempts + 1);
                    application.RecordEnrichmentFailure(collection.Collected, collection.Unavailable, now);
                    await repository.SaveChangesAsync(ct);
                    return StepResult.RetryLater;
                }
                application.CompleteEnrichment(collection.Collected.ToSnapshot(now), now);
                break;

            case ApplicationStatus.Scoring:
                var exposures = await OwnExposures.LoadAsync(repository, application.CompanyInn, application.Id, clock.GetUtcNow(), ct, loans);
                var decision = engine.Decide(application.ScoringBorrower!, application.Request, Today(), exposures);
                application.ApplyAutomaticDecision(decision, now);
                break;

            case ApplicationStatus.Signing:
                application.CompleteDisbursement(now);
                break;
        }

        await repository.SaveChangesAsync(ct);
        logger.LogInformation("Заявка {ApplicationId} → {Status}", application.Id, application.Status);
        return application.IsInPipeline ? StepResult.Advanced : StepResult.Finished;
    }

    /// <summary>
    /// Повторы шага исчерпаны (dead letter): заявка помечается задержанной с понятной причиной.
    /// Вызывается worker-ом в той же транзакции, что и перенос сообщения в dead letter.
    /// </summary>
    public async Task MarkStalledAsync(Guid applicationId, bool sourceUnavailable, CancellationToken ct)
    {
        var application = await repository.FindAsync(applicationId, ct);
        if (application is null || !application.IsInPipeline) return;
        var unavailable = application.Status == ApplicationStatus.Enrichment
            ? (application.PartialSnapshot ?? PartialSnapshot.Empty).Missing
            : [EnrichmentSources.Account];
        var reason = sourceUnavailable
            ? EnrichmentSources.NotResponding(unavailable, application.CompanyInn)
            : "техническая ошибка при обработке";
        application.MarkStalled(reason, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        logger.LogWarning("Заявка {ApplicationId} задержана в {Status}: {Reason}", application.Id, application.Status, reason);
    }

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
