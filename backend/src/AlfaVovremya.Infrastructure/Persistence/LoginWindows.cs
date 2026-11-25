using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public static class LoginWindows
{
    // В таблице только хэш ключа окна. IP-адрес и ИНН не нужны для уборки или анализа.
    private static string Key(string subject) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)));

    public static async Task<bool> TryTakeAsync(AppDbContext db, string subject, int limit, TimeSpan duration, CancellationToken ct)
    {
        if (limit <= 0) return false;
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO login_windows (subject, hits, expires_at) VALUES ({Key(subject)}, 1, now() + {duration})
            ON CONFLICT (subject) DO UPDATE
            SET hits = CASE WHEN login_windows.expires_at <= now() THEN 1 ELSE login_windows.hits + 1 END,
                expires_at = CASE WHEN login_windows.expires_at <= now() THEN EXCLUDED.expires_at ELSE login_windows.expires_at END
            WHERE login_windows.expires_at <= now() OR login_windows.hits < {limit}
            """, ct) == 1;
    }

    public static Task ClearAsync(AppDbContext db, string subject, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"DELETE FROM login_windows WHERE subject = {Key(subject)}", ct);
}
