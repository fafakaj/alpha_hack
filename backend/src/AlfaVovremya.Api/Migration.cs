using AlfaVovremya.Infrastructure.Documents;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Api;

/// <summary>
/// Режим <c>--migrate</c>: применить миграции, добавить материалы ленты и демо-данные, выйти. Так базу готовит один
/// процесс, а не каждый экземпляр API и worker наперегонки. Недоступные моки запуск стенда не останавливают:
/// без демо-данных он работает, без таблиц — нет.
/// </summary>
public static class Migration
{
    public const string Argument = "--migrate";

    /// <summary>Перенос файлов из БД в хранилище: копия, сверка. С «--delete» — удалить из БД проверенное.</summary>
    public const string DocumentsArgument = "--migrate-documents";

    public const string SnapshotsArgument = "--archive-snapshots";

    public static async Task<int> ImportPostgresAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<S3StateSession>() is null)
            throw new InvalidOperationException("Для импорта задайте Storage:Provider=s3");
        var source = services.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Укажите ConnectionStrings:Postgres исходной базы");
        await ActivatorUtilities.CreateInstance<PostgresStateImport>(scope.ServiceProvider).RunAsync(source, ct);
        Console.WriteLine("Состояние приложения опубликовано в S3");
        return 0;
    }

    public static async Task<int> BackupAsync(IServiceProvider services, string directory, bool restore, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var backup = ActivatorUtilities.CreateInstance<ObjectStoreBackup>(scope.ServiceProvider);
        if (restore) await backup.RestoreAsync(directory, ct);
        else await backup.BackupAsync(directory, ct);
        return 0;
    }

    public static async Task<int> ArchiveSnapshotsAsync(IServiceProvider services, string[] args, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var archive = scope.ServiceProvider.GetService<SnapshotArchive>();
        if (archive is null || args is not ([] or ["--apply"] or ["--restore"]))
        {
            Console.Error.WriteLine("Для S3 доступны --archive-snapshots, --archive-snapshots --apply и --archive-snapshots --restore");
            return 1;
        }
        if (args is ["--restore"])
            Console.WriteLine($"Восстановлено снимков в БД: {await archive.RestoreAsync(ct)}");
        else
        {
            var days = scope.ServiceProvider.GetRequiredService<IOptions<RetentionOptions>>().Value.ClosedSnapshotDays;
            var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
            var apply = args.Length != 0;
            var count = await archive.RunAsync(cutoff, apply, ct);
            Console.WriteLine(apply ? $"Перенесено в S3: {count}" : $"Подходит для переноса: {count}");
        }
        return 0;
    }

    public static async Task<int> MoveDocumentsAsync(IServiceProvider services, string[] args, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<S3StateSession>() is not null)
        {
            Console.Error.WriteLine("Для переноса исходной базы в S3 используйте --import-postgres");
            return 1;
        }
        var migration = scope.ServiceProvider.GetService<AlfaVovremya.Infrastructure.Documents.DocumentMigration>();
        if (migration is null)
        {
            Console.Error.WriteLine("Documents:Store не s3 — переносить некуда");
            return 1;
        }
        if (args is ["--restore"])
        {
            Console.WriteLine($"Восстановлено в PostgreSQL: {await migration.RestoreAsync(ct)}");
            return 0;
        }
        if (args is not ([] or ["--delete"])) return 2;
        var copied = await migration.CopyAsync(ct);
        var (verified, deleted) = await migration.VerifyAndDeleteAsync(args is ["--delete"], ct);
        Console.WriteLine($"Скопировано {copied}, сверено {verified}, удалено из БД {deleted}");
        return 0;
    }

    // Подготовить общее кольцо до одновременного старта API, worker и jobs.
    internal static async Task PrepareSessionKeysAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsSqlite())
        {
            _ = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("session-key-bootstrap").Protect(Array.Empty<byte>());
            return;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('session-key-bootstrap'))", ct);
        var protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("session-key-bootstrap");
        _ = protector.Protect(Array.Empty<byte>());
        await transaction.CommitAsync(ct);
    }

    /// <summary>Агентские договоры не зависят от демо-данных. Сбой не останавливает стенд: агент увидит «договор не найден».</summary>
    private static async Task EnsureAgentAgreementsAsync(IServiceProvider services, CancellationToken ct)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AlfaVovremya.Application.Agents.AgentAgreementService>().EnsureStubAgreementsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Migration)).LogError(ex, "Агентские договоры не созданы");
        }
    }

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await ActivatorUtilities.CreateInstance<DatabaseMigrator>(services).StartAsync(ct);
        await PrepareSessionKeysAsync(services, ct);
        await ActivatorUtilities.CreateInstance<FeedSeeder>(services).StartAsync(ct);
        await EnsureAgentAgreementsAsync(services, ct);
        if (services.GetRequiredService<IConfiguration>().GetValue("Demo:Seed", true))
            await ActivatorUtilities.CreateInstance<DemoSeeder>(services).SeedWithRetriesAsync(ct);
        return 0;
    }
}
