using System.Security.Cryptography;
using System.Text.Json;
using AlfaVovremya.Application.Collection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace AlfaVovremya.Infrastructure.Collection;

internal sealed class PilotModelRouter(PilotModelLedger ledger, PilotModelProvider provider,
    IConfiguration configuration, TimeProvider clock) : IPilotModelRouter, IDisposable
{
    private readonly SemaphoreSlim _localSlot = new(1);

    public async Task<PilotModelResult> RouteAsync(PilotModelRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.DealId == Guid.Empty || request.OperationId == Guid.Empty || request.Revision < 1 || !Enum.IsDefined(request.Task))
            return Rules("invalid_task");
        var template = request.Task is PilotModelTask.ClarifyingQuestion or PilotModelTask.Summary;
        if (request.Fragments == null || request.Fragments.Count > 3 || request.TemplateText?.Length > 4000
            || !template && request.TemplateText != null)
            return Rules("invalid_packet");
        var fragments = request.Fragments.ToArray();
        if (fragments.Any(f => f == null || f.Id == Guid.Empty || string.IsNullOrWhiteSpace(f.Text) || f.Text.Length > 2000)
            || fragments.DistinctBy(f => f.Id).Count() != fragments.Length)
            return Rules("invalid_fragment");
        var packet = new PilotTermPacket(fragments);
        var direct = template ? null : packet.Rules(digitsOnly: true);
        var fallback = template ? null : packet.Rules(digitsOnly: false);
        var templateText = template ? request.TemplateText : null;
        var reason = template ? "template" : fragments.Length == 0 ? "empty" : direct != null ? "explicit_term" : "language";
        try
        {
            var settings = ReadSettings();
            var paidBody = packet.Encode(local: false);
            var localBody = packet.Encode(local: true);
            var input = PilotTermPacket.InputUpperBound(paidBody);
            var useModels = reason == "language";
            var withinPaid = input <= PilotRoutingSettings.MaxInput;
            var localEndpoint = settings.LocalEndpoint();
            var reserve = useModels && withinPaid && request.ExternalPermission ? settings.UpperCost(input, clock.GetUtcNow()) : 0;
            if (useModels)
                reason = !withinPaid ? "input_limit" : !request.ExternalPermission ? "external_permission"
                    : !settings.PaidEnabled ? "paid_disabled" : "tariff_or_key";

            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, request.Revision, request.Task, fragments, request.ExternalPermission, templateText
            }, PilotTermPacket.Json)));
            var tariff = reserve > 0 ? settings.TariffSnapshot() : null;
            var admission = ledger.Claim(request, fingerprint, reserve, input, tariff, reason, ct, fallback,
                settings.GuaranteedGenerationLifetimeSeconds, settings.DealTokenLimit, settings.DailyTokenLimit);
            if (!admission.Owner) return admission.Previous ?? Rules(admission.Reason);
            reason = admission.Reason;
            PilotModelResult? result = null;
            if (admission.Paid)
            {
                // Recheck the switch, key and quote immediately before handing the immutable packet to HTTP.
                var current = ReadSettings();
                if (ct.IsCancellationRequested || current.UpperCost(input, clock.GetUtcNow()) != reserve
                    || current.DealTokenLimit != settings.DealTokenLimit || current.DailyTokenLimit != settings.DailyTokenLimit
                    || current.ApiKey != settings.ApiKey || current.TariffSnapshot() != tariff
                    || current.GuaranteedGenerationLifetimeSeconds != settings.GuaranteedGenerationLifetimeSeconds)
                {
                    ledger.CancelBeforeSend(admission.Attempt);
                    ct.ThrowIfCancellationRequested();
                    reason = "admission_changed";
                }
                else if (ledger.MarkDispatch(admission.Attempt, ct))
                {
                    var paid = await provider.SendAsync(packet, paidBody, admission.Attempt, settings.ApiKey, null, ct);
                    ledger.Record(admission.Attempt, paid);
                    if (ct.IsCancellationRequested) ledger.Finish(admission.Attempt, Rules("canceled"));
                    ct.ThrowIfCancellationRequested();
                    reason = paid.Reason;
                    if (paid.Reason is "ok" or "usage_unknown")
                        result = new(PilotModelRoute.RouterAi, reason, clock.GetUtcNow(), paid.Candidate);
                }
                else reason = "admission_expired";
            }
            if (useModels && result == null && localEndpoint != null && PilotTermPacket.InputUpperBound(localBody) <= PilotRoutingSettings.MaxInput)
            {
                if (_localSlot.Wait(0, ct))
                {
                    try
                    {
                        var current = ReadSettings();
                        var denial = ledger.TryStartLocal(admission.Attempt, PilotTermPacket.InputUpperBound(localBody),
                            current.DealTokenLimit, current.DailyTokenLimit);
                        if (denial == null)
                        {
                            var local = await provider.SendAsync(packet, localBody, admission.Attempt, null, localEndpoint, ct);
                            ledger.RecordLocal(admission.Attempt, local);
                            ct.ThrowIfCancellationRequested();
                            if (local.Reason == "ok") result = new(PilotModelRoute.LocalQwen, reason, clock.GetUtcNow(), local.Candidate);
                            else reason += "/" + local.Reason;
                        }
                        else reason = denial;
                    }
                    finally { _localSlot.Release(); }
                }
                else reason += "/local_busy";
            }
            result ??= Rules(reason, fallback, templateText);
            return ledger.Finish(admission.Attempt, result);
        }
        catch (PilotLedgerMismatchException)
        {
            ct.ThrowIfCancellationRequested();
            return Rules("ledger_witness_mismatch_restore_verified_ledger", fallback, templateText);
        }
        catch (Exception e) when (e is IOException or SqliteException or UnauthorizedAccessException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return Rules("ledger_unavailable", fallback, templateText);
        }
    }

    private PilotRoutingSettings ReadSettings()
    {
        try { return PilotRoutingSettings.Read(configuration); }
        catch (InvalidOperationException)
        {
            int Limit(string name, int fallback) => configuration[$"PilotModelRouting:{name}"] is { } raw
                ? (int.TryParse(raw, out var value) ? value : -1) : fallback;
            return new() { LocalBaseUrl = configuration["PilotModelRouting:LocalBaseUrl"],
                DealTokenLimit = Limit("DealTokenLimit", PilotRoutingSettings.MaxDealTokens),
                DailyTokenLimit = Limit("DailyTokenLimit", PilotRoutingSettings.MaxDailyTokens) };
        }
    }

    private PilotModelResult Rules(string reason, PilotTermCandidate? term = null, string? text = null) =>
        new(PilotModelRoute.Rules, reason, clock.GetUtcNow(), term, text);

    public void Dispose() => _localSlot.Dispose();
}
