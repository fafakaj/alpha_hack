using System.Data;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Xml.Linq;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Read a consistent legacy snapshot, validate it, and publish to a fresh S3 namespace.</summary>
public sealed class PostgresStateImport(S3StateSession state, IAmazonS3 s3, IOptions<DocumentStoreOptions> documents,
    IOptions<PipelineOptions> pipeline)
{
    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    // Earlier published versions used separate tables for archive metadata and repayment-plan changes.
    private static readonly Dictionary<string, string> LegacyTables = new()
    {
        ["login_windows"] = "subject TEXT PRIMARY KEY, hits INTEGER NOT NULL, expires_at INTEGER NOT NULL",
        ["snapshot_archives"] = "ApplicationId TEXT PRIMARY KEY REFERENCES loan_applications(Id) ON DELETE CASCADE, Key TEXT NOT NULL, Sha256 TEXT NOT NULL, SizeBytes INTEGER NOT NULL, ArchivedAt INTEGER NOT NULL",
        ["tranche_plan_changes"] = """
            Id TEXT PRIMARY KEY, Reason TEXT NOT NULL, Lines TEXT NOT NULL, Fingerprint TEXT NOT NULL, Status TEXT NOT NULL,
            RequestedBy TEXT NOT NULL, RequestedAt INTEGER NOT NULL, DecidedBy TEXT, DecidedAt INTEGER, Comment TEXT,
            SignedBy TEXT, SignedAt INTEGER, LoanId TEXT NOT NULL REFERENCES loans(Id) ON DELETE CASCADE
            """,
    };

    private static bool MissingInEarlierRelease(string table, string column) => (table, column) switch
    {
        ("agent_mandates", "PendingRenewal") or ("loans", "PlanChanges") => true,
        ("application_documents", "BankReceivedAt" or "BankReceivedBy") => true,
        ("application_history", "CollateralFinding" or "Contact" or "ContactClosed") => true,
        ("loan_applications", SnapshotArchive.HashColumn or SnapshotArchive.KeyColumn) => true,
        _ => false,
    };

    public Task RunAsync(string source, CancellationToken ct) => state.InitializeAsync(pipeline, ct, async (db, token) =>
    {
        await using var pg = new NpgsqlConnection(source);
        await pg.OpenAsync(token);
        await using var snapshot = await pg.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", pg)) await readOnly.ExecuteNonQueryAsync(token);

        var catalog = new Dictionary<string, HashSet<string>>();
        await using (var columns = new NpgsqlCommand("""
            SELECT c.relname, a.attname FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            WHERE n.nspname='public' AND c.relkind IN ('r','p')
            """, pg))
        await using (var reader = await columns.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
            {
                if (!catalog.TryGetValue(reader.GetString(0), out var names)) catalog[reader.GetString(0)] = names = [];
                names.Add(reader.GetString(1));
            }

        var tables = db.Model.GetRelationalModel().Tables.Where(t => t.Name != "number_counters").ToList();
        var unknown = catalog.Keys.Except(tables.Select(t => t.Name)).Except(LegacyTables.Keys).Except(["__EFMigrationsHistory"]).ToList();
        if (unknown.Count > 0) throw new InvalidDataException("Неизвестные таблицы источника: " + string.Join(", ", unknown));

        await db.Database.OpenConnectionAsync(token);
        var destination = (SqliteConnection)db.Database.GetDbConnection();
        await using var local = destination.BeginTransaction();
        await using (var defer = destination.CreateCommand())
        {
            defer.Transaction = local;
            defer.CommandText = "PRAGMA defer_foreign_keys=ON";
            await defer.ExecuteNonQueryAsync(token);
        }
        foreach (var table in tables)
        {
            var names = table.Columns.Select(c => c.Name).ToList();
            var rowVersions = table.Columns.Where(c => c.PropertyMappings.Any(p => p.Property.IsConcurrencyToken && p.Property.ClrType == typeof(uint)))
                .Select(c => c.Name).ToHashSet();
            if ((table.Name is "collection_revisions" or "collection_upload_windows") && !catalog.ContainsKey(table.Name)) continue;
            if (!catalog.TryGetValue(table.Name, out var original))
                throw new InvalidDataException($"В исходной базе отсутствует таблица {table.Name}");
            foreach (var extra in original.Except(names))
            {
                if ((table.Name, extra) is not (("agent_mandates", "PendingRenewal") or ("loans", "PlanChanges")))
                    throw new InvalidDataException($"Неизвестный столбец {table.Name}.{extra}");
                await ExecuteAsync($"ALTER TABLE {Quote(table.Name)} ADD COLUMN {Quote(extra)} TEXT");
                names.Add(extra);
            }
            foreach (var missing in names.Except(original).Except(rowVersions))
                if (!MissingInEarlierRelease(table.Name, missing))
                    throw new InvalidDataException($"В исходной базе отсутствует столбец {table.Name}.{missing}");
            if (table.Name == "document_contents") continue; // File payloads go directly from the source snapshot to S3.
            var projection = names.Select(n => rowVersions.Contains(n) ? "xmin::text::bigint" : original.Contains(n) ? Quote(n) : "NULL");
            await CopyRowsAsync(table.Name, names.ToArray(), projection);
        }
        foreach (var (name, definition) in LegacyTables.Where(t => catalog.ContainsKey(t.Key)))
        {
            await ExecuteAsync($"CREATE TABLE {Quote(name)} ({definition})");
            var names = catalog[name].Order(StringComparer.Ordinal).ToArray();
            await CopyRowsAsync(name, names, names.Select(Quote));
        }
        if (catalog.ContainsKey("snapshot_archives"))
            await ExecuteAsync("""
                UPDATE loan_applications AS app SET
                    SnapshotArchiveSha256 = COALESCE(app.SnapshotArchiveSha256, archive.Sha256),
                    SnapshotArchiveKey = COALESCE(app.SnapshotArchiveKey, archive.Key)
                FROM snapshot_archives AS archive
                WHERE archive.ApplicationId = app.Id AND app.Snapshot IS NULL
                  AND (app.SnapshotArchiveSha256 IS NULL OR app.SnapshotArchiveSha256 = archive.Sha256)
                """);

        async Task ExecuteAsync(string sql)
        {
            await using var command = destination.CreateCommand();
            command.Transaction = local;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token);
        }

        async Task CopyRowsAsync(string tableName, string[] names, IEnumerable<string> projection)
        {
            await using var select = new NpgsqlCommand($"SELECT {string.Join(",", projection)} FROM public.{Quote(tableName)}", pg);
            await using var reader = await select.ExecuteReaderAsync(token);
            await using var insert = destination.CreateCommand();
            insert.Transaction = local;
            var parameters = names.Select((_, i) => "$p" + i).ToArray();
            var fields = string.Join(",", names.Select(Quote));
            insert.CommandText = $"INSERT INTO {Quote(tableName)} ({fields}) VALUES ({string.Join(",", parameters)}) RETURNING {fields}";
            foreach (var name in parameters) insert.Parameters.Add(new SqliteParameter(name, DBNull.Value));
            long count = 0;
            while (await reader.ReadAsync(token))
            {
                for (var i = 0; i < names.Length; i++)
                {
                    var value = reader.GetValue(i);
                    insert.Parameters[i].Value = value switch
                    {
                        DateTime date => date.ToUniversalTime().Ticks,
                        decimal amount => amount.ToString(CultureInfo.InvariantCulture),
                        _ => value,
                    };
                }
                await using var stored = await insert.ExecuteReaderAsync(token);
                if (!await stored.ReadAsync(token)) throw new InvalidDataException($"Строка {tableName} не скопирована");
                for (var i = 0; i < names.Length; i++)
                    if (!MatchesSource(reader.GetValue(i), stored, i))
                        throw new InvalidDataException($"Скопированное значение {tableName}.{names[i]} отличается от исходного");
                count++;
            }
            await using var verify = destination.CreateCommand();
            verify.Transaction = local;
            verify.CommandText = $"SELECT COUNT(*) FROM {Quote(tableName)}";
            if ((long)(await verify.ExecuteScalarAsync(token))! != count)
                throw new InvalidDataException($"Количество строк {tableName} не совпало");
        }
        await CopySequencesAsync(pg, destination, local, token);
        await using (var check = destination.CreateCommand())
        {
            check.Transaction = local;
            check.CommandText = "PRAGMA foreign_key_check";
            if (await check.ExecuteScalarAsync(token) is not null) throw new InvalidDataException("Нарушены связи перенесённых записей");
            check.CommandText = "PRAGMA integrity_check";
            if (!Equals(await check.ExecuteScalarAsync(token), "ok")) throw new InvalidDataException("Нарушена структура копии");
        }
        await local.CommitAsync(token);
        await db.Database.CloseConnectionAsync();
        await ImportFilesAsync(pg, db, token);
        await VerifyObjectsAsync(db, token);
        var keys = new S3XmlRepository(s3, documents);
        foreach (var record in await db.DataProtectionKeys.AsNoTracking().Where(k => k.Xml != null).ToListAsync(token))
            keys.StoreElement(XElement.Parse(record.Xml!), record.FriendlyName ?? "");
        await snapshot.CommitAsync(token);
    });

    private static bool MatchesSource(object source, SqliteDataReader stored, int column) => source switch
    {
        DBNull => stored.IsDBNull(column),
        DateTime utc => stored.GetInt64(column) == utc.ToUniversalTime().Ticks,
        DateOnly day => stored.GetFieldValue<DateOnly>(column) == day,
        Guid id => stored.GetGuid(column) == id,
        decimal amount => stored.GetString(column) == amount.ToString(CultureInfo.InvariantCulture),
        byte[] bytes => ((byte[])stored.GetValue(column)).AsSpan().SequenceEqual(bytes),
        bool flag => stored.GetInt64(column) == (flag ? 1 : 0),
        int or long or short => stored.GetInt64(column) == Convert.ToInt64(source, CultureInfo.InvariantCulture),
        _ => Equals(source, stored.GetValue(column)),
    };

    private static async Task CopySequencesAsync(NpgsqlConnection pg, SqliteConnection db, SqliteTransaction tx, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand("""
            SELECT c.relname, t.relname FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid
            LEFT JOIN pg_depend d ON d.objid=c.oid AND d.classid='pg_class'::regclass AND d.deptype IN ('a','i')
            LEFT JOIN pg_class t ON d.refobjid=t.oid
            WHERE c.relkind='S' AND n.nspname='public'
            """, pg);
        var sequences = new List<(string Name, string? Table)>();
        await using (var rows = await query.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) sequences.Add((rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1)));
        foreach (var (name, table) in sequences)
        {
            await using var highWater = new NpgsqlCommand($"SELECT last_value - CASE WHEN is_called THEN 0 ELSE 1 END FROM public.{Quote(name)}", pg);
            var value = Convert.ToInt64(await highWater.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            await using var update = db.CreateCommand();
            update.Transaction = tx;
            if (table is null)
            {
                var owner = name switch
                {
                    "application_number_seq" => "loan_applications",
                    "loan_number_seq" => "loans",
                    _ => throw new InvalidDataException("Неизвестная последовательность " + name),
                };
                update.CommandText = $"INSERT INTO number_counters (Name, LastNumber) SELECT $name, MAX($value, COALESCE(MAX(Number),1000)) FROM {owner}";
            }
            else
            {
                update.CommandText = """
                    UPDATE sqlite_sequence SET seq=MAX(seq,$value) WHERE name=$name;
                    INSERT INTO sqlite_sequence (name,seq) SELECT $name,$value WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name=$name);
                    """;
            }
            update.Parameters.AddWithValue("$name", table ?? name);
            update.Parameters.AddWithValue("$value", value);
            await update.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task ImportFilesAsync(NpgsqlConnection pg, AppDbContext db, CancellationToken ct)
    {
        await using var select = new NpgsqlCommand("""
            SELECT c."Id", c."ApplicationId", c."Sha256", c."StoredAt", c."Content"
            FROM public.document_contents AS c
            """, pg);
        await using var reader = await select.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
        var pending = 0;
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetGuid(0);
            var application = reader.GetGuid(1);
            var hash = reader.GetString(2);
            var stamp = reader.GetDateTime(3);
            var content = reader.GetFieldValue<byte[]>(4);
            if (Convert.ToHexStringLower(SHA256.HashData(content)) != hash)
                throw new InvalidDataException($"Не совпал хеш документа {id}");
            var row = await db.DocumentObjects.FindAsync([id], ct);
            if (row is null)
            {
                row = new DocumentObject { Id = id, ApplicationId = application, Sha256 = hash,
                    SizeBytes = content.LongLength, StoredAt = stamp };
                db.DocumentObjects.Add(row);
            }
            if (row.ApplicationId != application || row.Sha256 != hash || row.SizeBytes != content.LongLength)
                throw new InvalidDataException($"Метаданные документа {id} расходятся с содержимым");
            if (row.Key is null)
            {
                row.Key = DocumentObject.KeyFor(application, id);
                using var stream = new MemoryStream(content, writable: false);
                var put = new PutObjectRequest { BucketName = documents.Value.Bucket, Key = row.Key,
                    InputStream = stream, ContentType = row.ContentType, UseChunkEncoding = false, IfNoneMatch = "*" };
                put.Metadata.Add("sha256", hash);
                try { await s3.PutObjectAsync(put, ct); }
                catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed) { }
            }
            if (++pending == 64)
            {
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                pending = 0;
            }
        }
        if (pending > 0) await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task VerifyObjectsAsync(AppDbContext db, CancellationToken ct)
    {
        await foreach (var row in db.DocumentObjects.AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            if (row.Key is null) throw new InvalidDataException($"Отсутствуют байты документа {row.Id}");
            using var get = await s3.GetObjectAsync(documents.Value.Bucket, row.Key, ct);
            if (get.ContentLength != row.SizeBytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(get.ResponseStream, ct)) != row.Sha256)
                throw new InvalidDataException($"Не прошёл сверку документ {row.Id}");
        }
        var archive = new SnapshotArchive(db, s3, documents);
        var snapshots = db.Applications.Where(a => EF.Property<string?>(a, SnapshotArchive.HashColumn) != null)
            .Select(a => new { a.Id, Hash = EF.Property<string>(a, SnapshotArchive.HashColumn), Key = EF.Property<string?>(a, SnapshotArchive.KeyColumn) });
        await foreach (var row in snapshots.AsAsyncEnumerable().WithCancellation(ct))
            await archive.ReadAsync(row.Id, row.Hash, row.Key, ct);
    }
}
