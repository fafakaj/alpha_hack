using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>The object store positively rejected this write because the expected revision had changed.</summary>
public sealed class S3CommitConflictException(Exception cause)
    : DbUpdateConcurrencyException("Другая операция уже обновила состояние в S3", cause);

/// <summary>A scoped working copy of one S3 object. Only a conditional PUT commits a new revision.</summary>
public sealed class S3StateSession(IAmazonS3 s3, IOptions<DocumentStoreOptions> options, S3StateCache cache) : DbConnectionInterceptor, IDisposable
{
    internal const string Key = "system/application-state/v1.sqlite";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("alfa-state-");
    private string? _etag;
    private string? _hash;
    private bool _failed;
    private string Bucket => options.Value.Bucket;
    private string PathName => Path.Combine(_directory.FullName, "state.sqlite");
    internal string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = PathName, Pooling = false, ForeignKeys = true,
    }.ToString();

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        LoadAsync(default).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result, CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        return result;
    }

    internal IInterceptor[] Interceptors => [this, new CommittedTransaction(this), new AutocommitCommand(this)];

    private sealed class CommittedTransaction(S3StateSession state) : DbTransactionInterceptor
    {
        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
            state.PublishChangesAsync().GetAwaiter().GetResult();

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => state.PublishChangesAsync();
    }

    private sealed class AutocommitCommand(S3StateSession state) : DbCommandInterceptor
    {
        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            if (command.Transaction is null && result > 0) state.PublishChangesAsync().GetAwaiter().GetResult();
            return result;
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null && result > 0) await state.PublishChangesAsync();
            return result;
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        // Pin the original revision for the whole business operation, including its earlier reads.
        if (_failed) throw new DbUpdateConcurrencyException("Повторите операцию в новом контексте");
        if (_etag is not null) return;
        (_etag, _hash) = await cache.CopyCurrentAsync(PathName, ct);
    }

    internal void BeginNextOperation(AppDbContext db)
    {
        if (_failed || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges() ||
            db.Database.GetDbConnection().State != System.Data.ConnectionState.Closed)
            throw new InvalidOperationException("Нельзя сменить ревизию во время записи");
        db.ChangeTracker.Clear();
        _etag = null;
        _hash = null;
    }

    private async Task PublishChangesAsync()
    {
        if (_failed || _etag is null) throw new DbUpdateConcurrencyException("Для записи нужна актуальная ревизия S3");
        await using var stream = File.OpenRead(PathName);
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
        if (digest == _hash) return;
        var previous = _etag;
        _failed = true; // the caller must discard the entire operation on an uncertain or rejected commit
        stream.Position = 0;
        var published = await PutAsync(stream, digest, previous, default);
        _etag = published;
        _hash = digest;
        _failed = false;
    }

    private async Task<string> PutAsync(Stream stream, string digest, string? previous, CancellationToken ct)
    {
        var request = new PutObjectRequest
        {
            BucketName = Bucket, Key = Key, InputStream = stream, AutoCloseStream = false,
            UseChunkEncoding = false, ContentType = "application/vnd.sqlite3",
            IfMatch = previous, IfNoneMatch = previous is null ? "*" : null,
        };
        request.Metadata.Add("sha256", digest);
        var attempt = Guid.NewGuid().ToString("N");
        request.Metadata.Add("commit-id", attempt);
        try { return (await s3.PutObjectAsync(request, ct)).ETag; }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is AmazonS3Exception || S3DocumentStore.Unavailable(ex)))
        {
            GetObjectMetadataResponse latest;
            try { latest = await s3.GetObjectMetadataAsync(Bucket, Key, ct); }
            catch (Exception check) when (!ct.IsCancellationRequested && (check is AmazonS3Exception || S3DocumentStore.Unavailable(check)))
            {
                throw new ExternalSourceUnavailableException("Хранилище состояния S3", new AggregateException(ex, check));
            }
            if (latest.Metadata["commit-id"] == attempt && latest.Metadata["sha256"] == digest) return latest.ETag;
            if (ex is AmazonS3Exception { StatusCode: HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict })
                throw new S3CommitConflictException(ex);
            throw new ExternalSourceUnavailableException("Хранилище состояния S3", ex);
        }
    }

    internal async Task<bool> ExistsAsync(CancellationToken ct)
    {
        try { await s3.GetObjectMetadataAsync(Bucket, Key, ct); return true; }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound && ex.ErrorCode != "NoSuchBucket") { return false; }
    }

    internal async Task InitializeAsync(IOptions<PipelineOptions> pipeline, CancellationToken ct,
        Func<AppDbContext, CancellationToken, Task>? import = null)
    {
        if (await ExistsAsync(ct))
        {
            if (import is not null) throw new InvalidOperationException("В S3 уже есть состояние приложения");
            await UpgradeExistingSchemaAsync(ct);
            return;
        }
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(ConnectionString).Options;
        await using (var db = new AppDbContext(dbOptions, pipeline))
        {
            await db.Database.EnsureCreatedAsync(ct);
            if (import is not null) await import(db, ct);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS login_windows(subject TEXT PRIMARY KEY, hits INTEGER NOT NULL, expires_at INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_login_windows_expiry ON login_windows(expires_at);
                """, ct);
            await ObjectStateSchema.CreateVersionTriggersAsync(db, ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=DELETE", ct);
        }
        await using var stream = File.OpenRead(PathName);
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        stream.Position = 0;
        try { await PutAsync(stream, digest, null, ct); }
        catch (DbUpdateConcurrencyException) when (import is null && !ct.IsCancellationRequested)
        {
            if (!await ExistsAsync(ct)) throw;
        }
    }

    /// <summary>Таблицы, которых нет в состоянии, созданном до них. Схема — та же, что даёт EnsureCreated.</summary>
    internal static readonly (string Table, string Ddl)[] TableAdditions = [
        ("agent_agreements", """
            CREATE TABLE "agent_agreements" ("Id" TEXT NOT NULL CONSTRAINT "PK_agent_agreements" PRIMARY KEY,
                "AgentId" TEXT NOT NULL, "Number" TEXT NOT NULL, "SignedOn" TEXT NOT NULL, "LegalName" TEXT NOT NULL,
                "Inn" TEXT NOT NULL, "Ogrnip" TEXT NOT NULL, "TaxRegime" TEXT NOT NULL, "Rate" TEXT NOT NULL,
                "MaxAmount" TEXT NOT NULL, "PayoutDay" INTEGER NOT NULL);
            CREATE UNIQUE INDEX "IX_agent_agreements_AgentId" ON "agent_agreements" ("AgentId");
            """),
        ("client_cashbacks", """
            CREATE TABLE "client_cashbacks" ("Id" TEXT NOT NULL CONSTRAINT "PK_client_cashbacks" PRIMARY KEY,
                "ApplicationId" TEXT NOT NULL, "CompanyInn" TEXT NOT NULL, "TrancheNo" INTEGER NOT NULL DEFAULT 1,
                "BaseAmount" TEXT NOT NULL, "Rate" TEXT NOT NULL, "Amount" TEXT NOT NULL, "AccruedAt" INTEGER NOT NULL,
                CONSTRAINT "FK_client_cashbacks_loan_applications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES "loan_applications" ("Id") ON DELETE CASCADE);
            CREATE UNIQUE INDEX "IX_client_cashbacks_ApplicationId_TrancheNo" ON "client_cashbacks" ("ApplicationId", "TrancheNo");
            CREATE INDEX "IX_client_cashbacks_CompanyInn" ON "client_cashbacks" ("CompanyInn");
            """),
    ];

    private async Task UpgradeExistingSchemaAsync(CancellationToken ct)
    {
        (string Table, string Column, string Type)[] additions = [
            ("application_documents", "BankReceivedAt", "INTEGER"), ("application_documents", "BankReceivedBy", "TEXT"),
            ("application_history", "CollateralFinding", "TEXT"), ("application_history", "Contact", "TEXT"),
            ("application_history", "ContactClosed", "INTEGER"),
            ("loan_applications", "CashbackRate", "TEXT")];
        for (var attempt = 0; ; attempt++)
        {
            var (etag, _) = await cache.CopyCurrentAsync(PathName, ct);
            var changed = false;
            await using (var connection = new SqliteConnection(ConnectionString))
            {
                await connection.OpenAsync(ct);
                foreach (var (table, column, type) in additions)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT 1 FROM pragma_table_info($table) WHERE name = $column";
                    command.Parameters.AddWithValue("$table", table);
                    command.Parameters.AddWithValue("$column", column);
                    if (await command.ExecuteScalarAsync(ct) is not null) continue;
                    command.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
                    command.Parameters.Clear();
                    await command.ExecuteNonQueryAsync(ct);
                    changed = true;
                }
                foreach (var (table, ddl) in TableAdditions)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $table";
                    command.Parameters.AddWithValue("$table", table);
                    if (await command.ExecuteScalarAsync(ct) is not null) continue;
                    command.CommandText = ddl;
                    command.Parameters.Clear();
                    await command.ExecuteNonQueryAsync(ct);
                    changed = true;
                }
            }
            if (!changed) return;
            await using var stream = File.OpenRead(PathName);
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            stream.Position = 0;
            try { await PutAsync(stream, digest, etag, ct); return; }
            catch (S3CommitConflictException) when (attempt < 4 && !ct.IsCancellationRequested) { }
        }
    }

    public void Dispose() => _directory.Delete(recursive: true);
}

public sealed class S3StateHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<S3StateSession>();
        return await session.ExistsAsync(cancellationToken)
            ? HealthCheckResult.Healthy("Состояние приложения доступно")
            : HealthCheckResult.Unhealthy("В бакете нет состояния приложения");
    }
}
