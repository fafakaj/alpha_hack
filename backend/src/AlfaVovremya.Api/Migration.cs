using AlfaVovremya.Infrastructure.Persistence;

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

    public static async Task<int> MoveDocumentsAsync(IServiceProvider services, bool delete, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var migration = scope.ServiceProvider.GetService<AlfaVovremya.Infrastructure.Documents.DocumentMigration>();
        if (migration is null)
        {
            Console.Error.WriteLine("Documents:Store не s3 — переносить некуда");
            return 1;
        }
        var copied = await migration.CopyAsync(ct);
        var (verified, deleted) = await migration.VerifyAndDeleteAsync(delete, ct);
        Console.WriteLine($"Скопировано {copied}, сверено {verified}, удалено из БД {deleted}");
        return 0;
    }

    /// <summary>Копия файлов хранилища в папку и обратно: scripts/backup.py.</summary>
    public const string BackupArgument = "--backup-documents", RestoreArgument = "--restore-documents";

    public static async Task<int> BackupAsync(IServiceProvider services, string folder, bool restore, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var backup = scope.ServiceProvider.GetService<AlfaVovremya.Infrastructure.Documents.DocumentBackup>();
        if (backup is null)
        {
            Console.Error.WriteLine("Documents:Store не s3 — файлы в базе, отдельная копия не нужна");
            return 1;
        }
        var (files, bytes) = restore ? await backup.RestoreAsync(folder, ct) : await backup.SaveAsync(folder, ct);
        Console.WriteLine($"{(restore ? "Восстановлено" : "Скопировано")} файлов: {files}, байт: {bytes}, хеши сошлись");
        return 0;
    }

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await ActivatorUtilities.CreateInstance<DatabaseMigrator>(services).StartAsync(ct);
        await ActivatorUtilities.CreateInstance<FeedSeeder>(services).StartAsync(ct);
        if (services.GetRequiredService<IConfiguration>().GetValue("Demo:Seed", true))
            await ActivatorUtilities.CreateInstance<DemoSeeder>(services).SeedWithRetriesAsync(ct);
        return 0;
    }
}
