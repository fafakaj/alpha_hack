using System.Diagnostics;
using System.Text.Json;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Infrastructure.Documents;

internal sealed partial class PilotDocumentReader
{
    private readonly SemaphoreSlim skillSlot = new(1);
    public async Task<PilotDocumentReadResult> ReadVersionAsync(Guid deal, Guid source, int version, string fileName,
        string contentType, ReadOnlyMemory<byte> content, string tenantInn, CancellationToken ct)
    {
        Task<PilotDocumentReadResult> Direct() => ReadAsync(fileName, contentType, content, tenantInn, ct);
        var python = Environment.GetEnvironmentVariable("PILOT_SKILLS_PYTHON");
        var program = Environment.GetEnvironmentVariable("PILOT_SKILLS_PROGRAM");
        if (string.IsNullOrEmpty(python) || string.IsNullOrEmpty(program) || !File.Exists(program) ||
            content.Length is 0 or > (int)DocumentPolicy.MaxSizeBytes || !Inn.IsValid(tenantInn)) return await Direct();
        try { new DocumentPolicy().Validate(new(fileName, contentType, content.ToArray())); }
        catch (DomainException) { return await Direct(); }

        var format = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => ("pdf", "read_pdf"), ".jpg" or ".jpeg" => ("jpeg", "read_jpeg"),
            ".png" => ("png", "read_png"), ".csv" => ("csv", "read_statement_csv"), ".txt" => ("1c", "read_statement_1c"),
            _ => throw new DomainException("Неизвестный формат")
        };
        if (!await skillSlot.WaitAsync(0, ct)) return await Direct();
        PilotDocumentReadResult? read = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(36));
            var start = new ProcessStartInfo(python) { RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false };
            start.Environment.Clear();
            start.Environment["LANG"] = "C.UTF-8";
            start.ArgumentList.Add("-I");
            start.ArgumentList.Add(program);
            using var child = Process.Start(start) ?? throw new IOException("Skill worker unavailable");
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { source, version, format = format.Item1 }));
                var call = await Packet(child, deadline.Token);
                if (call.GetProperty("tool").GetString() != format.Item2 || call.GetProperty("source").GetGuid() != source ||
                    call.GetProperty("version").GetInt32() != version) throw new InvalidDataException("Invalid skill binding");
                read = await Direct();
                var pages = read.Pages.Where(p => read.AllowsLanguageTask && p.Issue != null).Take(3).Select(p => new
                {
                    page = p.PageNumber, role = p.Role.ToString().ToLowerInvariant(), issue = p.Issue,
                    // Only already grounded fragments from this authorized attachment. Foreign pages have no facts.
                    quote = p.Facts.FirstOrDefault(f => f.Excerpt.Length <= 160)?.Excerpt
                }).ToArray();
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { status = read.Status.ToString(), pages }));
                var reply = await Packet(child, deadline.Token);
                if (reply.TryGetProperty("advice", out var context))
                {
                    var advice = !read.AllowsLanguageTask || routing == null || context.ValueKind != JsonValueKind.String ? null :
                        await routing.DocumentAdviceAsync(deal, source, version, context.GetString()!, deadline.Token);
                    await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { action = advice ?? "replace" }));
                    reply = await Packet(child, deadline.Token);
                }
                child.StandardInput.Close();
                if (reply.GetProperty("source").GetGuid() != source || reply.GetProperty("version").GetInt32() != version)
                    throw new InvalidDataException("Invalid skill reply");
                return read with { Skill = reply.GetProperty("skill").GetString(), NextStep = reply.GetProperty("nextStep").GetString() };
            }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
                await errors;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or OperationCanceledException or
            System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return read ?? await Direct();
        }
        finally { skillSlot.Release(); }
    }

    private static async Task<JsonElement> Packet(Process worker, CancellationToken ct)
    {
        var message = await worker.StandardOutput.ReadLineAsync(ct);
        if (message is not { Length: > 0 and <= 4096 }) throw new InvalidDataException("Invalid skill response");
        using var json = JsonDocument.Parse(message);
        return json.RootElement.Clone();
    }
}
