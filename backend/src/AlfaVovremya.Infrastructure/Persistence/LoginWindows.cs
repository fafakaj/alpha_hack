using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Infrastructure.Persistence;

public static class LoginWindows
{
    // В таблице только хэш ключа окна. IP-адрес и ИНН не нужны для уборки или анализа.
    private static string Key(string subject) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)));

    public static Task<bool> TryTakeAsync(IServiceScopeFactory scopes, string subject, int limit, TimeSpan duration, CancellationToken ct) =>
        RunAsync(scopes, db => TryTakeAsync(db, subject, limit, duration, ct), ct);

    public static Task ClearAsync(IServiceScopeFactory scopes, string subject, CancellationToken ct) =>
        RunAsync(scopes, db => db.Database.ExecuteSqlAsync($"DELETE FROM login_windows WHERE subject = {Key(subject)}", ct), ct);

    private static async Task<T> RunAsync<T>(IServiceScopeFactory scopes, Func<AppDbContext, Task<T>> operation, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            try { return await operation(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
            catch (S3CommitConflictException) when (attempt < 7)
            {
                await Task.Delay(Random.Shared.Next(10, 30) * (1 << attempt), ct);
            }
        }
    }

    private static async Task<bool> TryTakeAsync(AppDbContext db, string subject, int limit, TimeSpan duration, CancellationToken ct)
    {
        if (limit <= 0) return false;
        if (db.Database.IsSqlite())
        {
            var now = DateTimeOffset.UtcNow;
            return await db.Database.ExecuteSqlAsync($"""
                INSERT INTO login_windows (subject, hits, expires_at) VALUES ({Key(subject)}, 1, {(now + duration).UtcTicks})
                ON CONFLICT (subject) DO UPDATE
                SET hits = CASE WHEN login_windows.expires_at <= {now.UtcTicks} THEN 1 ELSE login_windows.hits + 1 END,
                    expires_at = CASE WHEN login_windows.expires_at <= {now.UtcTicks} THEN EXCLUDED.expires_at ELSE login_windows.expires_at END
                WHERE login_windows.expires_at <= {now.UtcTicks} OR login_windows.hits < {limit}
                """, ct) == 1;
        }
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO login_windows (subject, hits, expires_at) VALUES ({Key(subject)}, 1, now() + {duration})
            ON CONFLICT (subject) DO UPDATE
            SET hits = CASE WHEN login_windows.expires_at <= now() THEN 1 ELSE login_windows.hits + 1 END,
                expires_at = CASE WHEN login_windows.expires_at <= now() THEN EXCLUDED.expires_at ELSE login_windows.expires_at END
            WHERE login_windows.expires_at <= now() OR login_windows.hits < {limit}
            """, ct) == 1;
    }
}
