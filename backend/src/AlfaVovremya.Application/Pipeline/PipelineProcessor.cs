using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Applications;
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
/// </summary>
public sealed class PipelineProcessor(
    ILoanApplicationRepository repository,
    IBorrowerDataGateway gateway,
    DecisionEngine engine,
    TimeProvider clock,
    ILogger<PipelineProcessor> logger)
{
    public async Task<StepResult> AdvanceAsync(Guid applicationId, CancellationToken ct)
    {
        var application = await repository.FindAsync(applicationId, ct);
        if (application is null || !application.IsInPipeline) return StepResult.Skipped;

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
                    application.CompleteValidation(account.HasStatements, now);
                }
                catch (ExternalSourceUnavailableException ex)
                {
                    // Как и на обогащении: заявка не зависает в dead letter, а ждёт и повторяет запрос с backoff
                    logger.LogWarning("Заявка {ApplicationId}: {Source} недоступен на проверке данных", application.Id, ex.SourceName);
                    return StepResult.RetryLater;
                }
                break;

            case ApplicationStatus.Enrichment:
                try
                {
                    // Повтор после сбоя запрашивает только недостающие источники: полный запрос в БКИ — один на заявку
                    var snapshot = await gateway.CollectAsync(application.CompanyInn, BureauRequestKind.Full, ct, application.PartialSnapshot);
                    application.CompleteEnrichment(snapshot, now);
                }
                catch (ExternalSourceUnavailableException ex)
                {
                    logger.LogWarning("Заявка {ApplicationId}: {Source} недоступен, попытка {Attempt}", application.Id, ex.SourceName, application.EnrichmentAttempts + 1);
                    application.RecordEnrichmentFailure(ex.SourceName, ex.Obtained ?? application.PartialSnapshot, now);
                    await repository.SaveChangesAsync(ct);
                    return StepResult.RetryLater;
                }
                break;

            case ApplicationStatus.Scoring:
                var exposures = await OwnExposures.LoadAsync(repository, application.CompanyInn, application.Id, ct);
                var decision = engine.Decide(application.Snapshot!, application.Request, Today(), exposures);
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

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
