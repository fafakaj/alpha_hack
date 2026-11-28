using System.Security.Cryptography;
using System.Text.Json;
using AlfaVovremya.Application.Collection;
using Microsoft.Data.Sqlite;

namespace AlfaVovremya.Infrastructure.Collection;

internal sealed partial class PilotModelRouter
{
    // The document has no external consent. Only the local provider may suggest a client instruction.
    public async Task<string?> DocumentAdviceAsync(Guid deal, Guid source, int version, string context, CancellationToken ct)
    {
        if (deal == Guid.Empty || source == Guid.Empty || version < 1 || context.Length is 0 or > 2000) return null;
        var settings = ReadSettings();
        var endpoint = settings.LocalEndpoint();
        if (endpoint == null) return null;
        var packet = JsonSerializer.SerializeToUtf8Bytes(new {
            model = PilotRoutingSettings.LocalModel, stream = false, think = false, format = "json",
            messages = new[] { new { role = "user", content = context } },
            options = new { temperature = 0, num_ctx = 4096, num_predict = PilotRoutingSettings.MaxOutput }
        }, PilotTermPacket.Json);
        var input = PilotTermPacket.InputUpperBound(packet);
        if (input > PilotRoutingSettings.MaxInput || !_localSlot.Wait(0, ct)) return null;
        try
        {
            var request = new PilotModelRequest(deal, version, source, PilotModelTask.ClarifyingQuestion, []);
            var admission = ledger.Claim(request, Convert.ToHexString(SHA256.HashData(packet)), 0, input, null, "document",
                ct, dealLimit: settings.DealTokenLimit, dailyLimit: settings.DailyTokenLimit);
            if (!admission.Owner) return admission.Previous?.TemplateText;
            var denial = ledger.TryStartLocal(admission.Attempt, input, settings.DealTokenLimit, settings.DailyTokenLimit);
            if (denial != null) { ledger.Finish(admission.Attempt, Rules(denial)); return null; }
            var reply = await provider.SendAsync(null, packet, admission.Attempt, null, endpoint, ct);
            ledger.RecordLocal(admission.Attempt, reply);
            ct.ThrowIfCancellationRequested();
            var result = reply.Advice is { } advice
                ? new PilotModelResult(PilotModelRoute.LocalQwen, reply.Reason, clock.GetUtcNow(), TemplateText: advice)
                : Rules(reply.Reason);
            return ledger.Finish(admission.Attempt, result).TemplateText;
        }
        catch (Exception e) when (e is IOException or SqliteException or UnauthorizedAccessException or JsonException) { return null; }
        finally { _localSlot.Release(); }
    }
}
