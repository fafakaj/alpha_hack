using System.Text.Json;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

internal sealed partial class CollectionStore
{
    internal async Task<int> UpdateUploadAsync(string inn, Guid lease, bool release, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var windows = db.Set<CollectionUploadWindow>();
        var window = await windows.FindAsync([inn], ct);
        if (window == null)
        {
            if (release) return 0;
            window = new() { CompanyInn = inn };
            windows.Add(window);
        }
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var attempts = JsonSerializer.Deserialize<List<long>>(window.Attempts)!;
        var active = JsonSerializer.Deserialize<Dictionary<Guid, long>>(window.Active)!;
        attempts.RemoveAll(at => at <= now - 60000);
        foreach (var id in active.Where(p => p.Value <= now).Select(p => p.Key).ToList()) active.Remove(id);
        var retry = 0;
        if (release) active.Remove(lease);
        else
        {
            var rate = Math.Clamp(config.GetValue("Collection:UploadsPerMinute", 10), 1, 10);
            var concurrent = Math.Clamp(config.GetValue("Collection:ConcurrentUploads", 2), 1, 2);
            if (attempts.Count >= rate) retry = (int)Math.Ceiling((attempts[^rate] + 60000 - now) / 1000d);
            else if (active.Count >= concurrent) retry = (int)Math.Ceiling((active.Values.Min() - now) / 1000d);
            if (retry == 0) active.Add(lease, now + 60000);
            attempts.Add(now);
            if (attempts.Count > 10) attempts.RemoveRange(0, attempts.Count - 10);
        }
        window.Revision++;
        window.Active = JsonSerializer.Serialize(active);
        window.Attempts = JsonSerializer.Serialize(attempts);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return retry;
    }

    // A durable lease serializes parsing before either replica opens the dossier's writable snapshot.
    internal async Task<bool> ParseLeaseAsync(Guid dossier, Guid owner, bool release, CancellationToken ct)
    {
        var key = "parse/" + dossier.ToString("N");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var windows = db.Set<CollectionUploadWindow>();
        var window = await windows.FindAsync([key], ct);
        if (window == null)
        {
            if (release) return false;
            window = new() { CompanyInn = key };
            windows.Add(window);
        }
        var active = JsonSerializer.Deserialize<Dictionary<Guid, long>>(window.Active)!;
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (release)
        {
            if (!active.Remove(owner)) return false;
        }
        else
        {
            if (active.Values.Any(expiry => expiry > now)) return false;
            active.Clear();
            active.Add(owner, now + 120000);
        }
        window.Active = JsonSerializer.Serialize(active);
        window.Revision++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    internal static Task<bool> ParseLeaseAsync(IServiceScopeFactory scopes, Guid dossier, Guid owner, bool release, CancellationToken ct) =>
        WriteAsync(scopes, sp => sp.GetRequiredService<CollectionStore>().ParseLeaseAsync(dossier, owner, release, ct), ct);

    internal static async Task<CollectionSubmission> ReadSubmissionAsync(string inn, HttpContext http,
        IServiceScopeFactory scopes, CancellationToken ct)
    {
        // URL-encoded messages cannot carry files. A multipart request reserves capacity before body parsing.
        if (http.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            return await CollectionSubmission.ReadAsync(http.Request, ct);
        var lease = Guid.NewGuid();
        var retry = await WriteAsync(scopes, sp => sp.GetRequiredService<CollectionStore>()
            .UpdateUploadAsync(inn, lease, false, ct), ct);
        if (retry > 0)
        {
            http.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
            throw new BadHttpRequestException($"Лимит загрузок. Повторите через {retry} с.", 429);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { return await CollectionSubmission.ReadAsync(http.Request, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BadHttpRequestException("Истекло время загрузки файла", 408);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await WriteAsync(scopes, sp => sp.GetRequiredService<CollectionStore>()
                .UpdateUploadAsync(inn, lease, true, cleanup.Token), cleanup.Token);
        }
    }
}
