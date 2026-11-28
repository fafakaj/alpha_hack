using System.Text.Json;
using AlfaVovremya.Application.Collection;
using Microsoft.Data.Sqlite;

namespace AlfaVovremya.Infrastructure.Collection;

internal sealed class PilotLedgerMismatchException() : IOException("Restore the matching ledger or reconcile offline against verified provider records. Keep the independent witness.");

/// <summary>One pre-provisioned SQLite file on a durable volume shared by all model workers on the host.
/// Requests open it read/write without CREATE. Losing the volume must never mint a new budget.</summary>
public sealed partial class PilotModelLedger
{
    public sealed record PendingCharge(string Attempt, string Day, decimal ReserveRub, string Reason);
    public sealed record BudgetReport(string Day, decimal ChargedRub, decimal ReservedRub, decimal AvailableRub,
        IReadOnlyList<PendingCharge> Pending);

    public BudgetReport ReadBudget()
    {
        using var db = Open();
        using var tx = BeginChecked(db, readOnly: true);
        var day = _clock.GetUtcNow().ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var charged = Convert.ToInt64(Scalar(tx, "SELECT COALESCE(SUM(charged),0) FROM charges WHERE day=$d", ("d", day)));
        using var query = Command(tx, """
            SELECT attempt,day,reserved,reason || CASE
              WHEN active=0 THEN '/billing_pending'
              WHEN sent IS NULL THEN '/not_dispatched'
              WHEN slot_until IS NOT NULL THEN '/slot_until_utc_ms=' || slot_until
              ELSE '/slot_held_verify_provider_end_or_final_receipt' END
            FROM charges WHERE charged IS NULL ORDER BY reserved_at,attempt
            """);
        using var rows = query.ExecuteReader();
        var pending = new List<PendingCharge>();
        while (rows.Read())
            pending.Add(new(rows.GetString(0), rows.GetString(1), rows.GetInt64(2) / (decimal)PilotRoutingSettings.UnitsPerRub, rows.GetString(3)));
        var reservedRub = pending.Sum(p => p.ReserveRub);
        var chargedRub = charged / (decimal)PilotRoutingSettings.UnitsPerRub;
        return new(day, chargedRub, reservedRub, PilotRoutingSettings.Budget / (decimal)PilotRoutingSettings.UnitsPerRub - chargedRub - reservedRub, pending);
    }

    private readonly string? _path;
    private readonly string? _witnessPath;
    private readonly TimeProvider _clock;
    private static readonly string? BootId = ReadBootId();

    private static string? ReadBootId()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try { return Guid.TryParse(File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), out var id) ? id.ToString("N") : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public PilotModelLedger(string? path, TimeProvider clock, string? witnessPath = null)
    {
        _path = path;
        _witnessPath = witnessPath;
        _clock = clock;
    }

    // Explicit operator action for a fresh pilot only. Restore the actual ledger on recovery.
    public void Initialize()
    {
        CheckPaths();
        if (File.Exists(_path) || File.Exists(_witnessPath))
        {
            // Never adopt a legacy/restored file or recreate the missing half.
            using var existing = Open();
            using var check = BeginChecked(existing);
            var version = Convert.ToInt32(Scalar(check, "PRAGMA main.user_version"));
            if (version == 0) InitializeTokens(check);
            else if (version != 1) throw new IOException("Unsupported pilot ledger version");
            check.Commit();
            return;
        }
        using (new FileStream(_witnessPath!, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using (new FileStream(_path!, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using var db = Open();
        using var tx = db.BeginTransaction();
        Exec(tx, """
            CREATE TABLE ledger_head(id INTEGER PRIMARY KEY CHECK(id=1), lineage TEXT NOT NULL, seq INTEGER NOT NULL);
            CREATE TABLE witness.witness_head(id INTEGER PRIMARY KEY CHECK(id=1), lineage TEXT NOT NULL, seq INTEGER NOT NULL);
            INSERT INTO ledger_head VALUES(1,$lineage,0);
            INSERT INTO witness.witness_head VALUES(1,$lineage,0);
            CREATE TABLE IF NOT EXISTS operations (
                deal TEXT NOT NULL, op TEXT NOT NULL, fingerprint TEXT NOT NULL,
                attempt TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL, task TEXT NOT NULL,
                created INTEGER NOT NULL, local_started INTEGER, result TEXT, completed INTEGER,
                PRIMARY KEY(deal,op));
            CREATE TABLE IF NOT EXISTS charges (
                attempt TEXT PRIMARY KEY REFERENCES operations(attempt), deal TEXT NOT NULL,
                day TEXT NOT NULL, reserved INTEGER NOT NULL, charged INTEGER,
                active INTEGER NOT NULL, reserved_at INTEGER NOT NULL, sent INTEGER, settled INTEGER, receipt TEXT UNIQUE,
                generation_max_seconds INTEGER, slot_until INTEGER, slot_until_tick INTEGER, slot_boot TEXT,
                model TEXT NOT NULL, tariff TEXT NOT NULL, input_bound INTEGER NOT NULL,
                output_bound INTEGER NOT NULL, prompt_tokens INTEGER, completion_tokens INTEGER,
                reason TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS charges_day ON charges(day);
            CREATE INDEX IF NOT EXISTS charges_deal ON charges(deal);
            CREATE TABLE IF NOT EXISTS circuit (
                id INTEGER PRIMARY KEY CHECK(id=1), failures INTEGER NOT NULL DEFAULT 0,
                retry_at INTEGER NOT NULL DEFAULT 0, probe TEXT, frozen INTEGER NOT NULL DEFAULT 0);
            INSERT OR IGNORE INTO circuit(id) VALUES(1);
            """, ("lineage", Guid.NewGuid().ToString("N")));
        InitializeTokens(tx);
        tx.Commit();
    }

    internal sealed record Admission(string Attempt, string Reason, bool Paid = false,
        bool Owner = true, PilotModelResult? Previous = null);

    internal Admission Claim(PilotModelRequest r, string fingerprint, long reserve, int input, string? tariff,
        string reason, CancellationToken ct, PilotTermCandidate? rulesCandidate = null, int? generationMaxSeconds = null,
        int dealLimit = PilotRoutingSettings.MaxDealTokens, int dailyLimit = PilotRoutingSettings.MaxDailyTokens)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        var now = _clock.GetUtcNow();
        // A dead owner that never crossed MarkDispatch provably never called the adapter.
        // MarkDispatch uses the same writer lock and cannot revive an expired claim.
        Exec(tx, """
            UPDATE circuit SET probe=NULL WHERE probe IN
                (SELECT attempt FROM charges WHERE sent IS NULL AND reserved_at<$cutoff);
            DELETE FROM token_attempts WHERE route='paid' AND attempt IN
                (SELECT attempt FROM charges WHERE sent IS NULL AND reserved_at<$cutoff);
            DELETE FROM charges WHERE sent IS NULL AND reserved_at<$cutoff;
            """, ("cutoff", now.AddSeconds(-30).ToUnixTimeMilliseconds()));
        var deal = r.DealId.ToString("N");
        var op = r.OperationId.ToString("N");
        using (var lookup = Command(tx, "SELECT fingerprint,result,created,attempt FROM operations WHERE deal=$d AND op=$o", ("d", deal), ("o", op)))
        using (var rows = lookup.ExecuteReader())
        {
            if (rows.Read())
            {
                if (rows.GetString(0) != fingerprint) return new("", "operation_conflict", Owner: false);
                var previous = rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<PilotModelResult>(rows.GetString(1));
                if (previous == null && rows.GetInt64(2) < now.AddMinutes(-1).ToUnixTimeMilliseconds())
                {
                    // Both adapter deadlines have passed. Publish one rules result after an owner crash.
                    // A delayed owner must return this same result. Billing is settled independently.
                    var interrupted = rows.GetString(3);
                    rows.Close();
                    previous = new(PilotModelRoute.Rules, "interrupted", now, rulesCandidate, r.TemplateText);
                    StoreResult(tx, interrupted, previous);
                    tx.Commit();
                }
                return new("", "operation_pending", Owner: false, Previous: previous);
            }
        }
        var attempt = Guid.NewGuid().ToString("N");
        Exec(tx, """
            INSERT INTO operations(deal,op,fingerprint,attempt,revision,task,created)
            VALUES($d,$o,$f,$a,$v,$t,$n)
            """, ("d", deal), ("o", op), ("f", fingerprint), ("a", attempt), ("v", r.Revision),
            ("t", r.Task.ToString()), ("n", now.ToUnixTimeMilliseconds()));
        if (reserve > 0)
        {
            // Wall time is only an operator estimate. Stopwatch is shared across processes on this host.
            // After a known reboot, waiting the full contractual bound from boot is conservative.
            Exec(tx, """
                UPDATE charges SET active=0 WHERE active=1 AND slot_until_tick IS NOT NULL AND
                  CASE WHEN slot_boot IS NOT NULL AND $boot IS NOT NULL AND slot_boot<>$boot
                    THEN generation_max_seconds * $frequency ELSE slot_until_tick END <= $tick
                """, ("boot", BootId), ("frequency", _clock.TimestampFrequency), ("tick", _clock.GetTimestamp()));
            var day = now.ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            reason = (string)Scalar(tx, """
                SELECT CASE
                  WHEN frozen=1 THEN 'billing_discrepancy'
                  WHEN retry_at>$n OR probe IS NOT NULL THEN 'circuit_open'
                  WHEN (SELECT COUNT(*) FROM charges WHERE deal=$d)>=6 THEN 'deal_limit'
                  WHEN (SELECT COUNT(*) FROM charges WHERE active=1)>=2 THEN
                    CASE WHEN EXISTS(SELECT 1 FROM charges WHERE active=1 AND sent IS NOT NULL
                         AND slot_until IS NULL AND reason<>'awaiting_report') THEN 'slot_held_verify_provider_end_or_final_receipt'
                         WHEN EXISTS(SELECT 1 FROM charges WHERE active=1 AND slot_until IS NOT NULL) THEN 'slot_held_until_provider_deadline'
                         ELSE 'external_busy' END
                  WHEN (SELECT COALESCE(SUM(COALESCE(charged,reserved)),0) FROM charges
                        WHERE day=$day OR charged IS NULL)>$available THEN 'budget'
                  ELSE 'reserved' END FROM circuit WHERE id=1
                """, ("n", now.ToUnixTimeMilliseconds()), ("d", deal), ("day", day), ("available", PilotRoutingSettings.Budget - reserve))!;
            if (reason == "reserved")
                reason = ReserveTokens(tx, attempt, "paid", day, input, dealLimit, dailyLimit) ?? reason;
            if (reason == "reserved")
            {
                Exec(tx, """
                    INSERT INTO charges(attempt,deal,day,reserved,active,reserved_at,model,tariff,input_bound,output_bound,reason,generation_max_seconds)
                    VALUES($a,$d,$day,$r,1,$n,$m,$t,$i,$out,'dispatch_pending',$max);
                    UPDATE circuit SET probe=$a WHERE retry_at>0;
                    """, ("a", attempt), ("d", deal), ("day", day), ("r", reserve), ("n", now.ToUnixTimeMilliseconds()),
                    ("m", PilotRoutingSettings.Model), ("t", tariff), ("i", input), ("out", PilotRoutingSettings.MaxOutput),
                    ("max", generationMaxSeconds is > 0 ? generationMaxSeconds : null));
            }
        }
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        return new(attempt, reason, reason == "reserved");
    }

    internal bool MarkDispatch(string attempt, CancellationToken ct)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        if (ct.IsCancellationRequested)
        {
            Release(tx, attempt);
            tx.Commit();
            ct.ThrowIfCancellationRequested();
        }
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        using var c = Command(tx, """
            UPDATE charges SET sent=$n, reason='awaiting_report'
            WHERE attempt=$a AND sent IS NULL AND reserved_at>=$cutoff
                AND (SELECT frozen=0 AND (retry_at=0 OR probe=$a) FROM circuit WHERE id=1)
            """, ("a", attempt), ("n", now), ("cutoff", now - 30_000));
        var changed = c.ExecuteNonQuery() == 1;
        if (!changed) Release(tx, attempt);
        tx.Commit();
        return changed;
    }

    // Called ONLY when the adapter has not entered SendAsync.
    internal void CancelBeforeSend(string attempt)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        Release(tx, attempt);
        tx.Commit();
    }

    private static void Release(SqliteTransaction tx, string attempt) =>
        Exec(tx, """
            UPDATE circuit SET probe=NULL WHERE probe=$a AND EXISTS
                (SELECT 1 FROM charges WHERE attempt=$a AND sent IS NULL);
            DELETE FROM token_attempts WHERE route='paid' AND attempt IN
                (SELECT attempt FROM charges WHERE attempt=$a AND sent IS NULL);
            DELETE FROM charges WHERE attempt=$a AND sent IS NULL;
            """, ("a", attempt));

    internal void Record(string attempt, PilotProviderReply reply)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        RecordTokens(tx, attempt, "paid", reply);
        if (reply.Receipt is { } receipt)
        {
            if (reply.ResponseEnded && reply.CostRub is decimal cost) Settle(tx, attempt, receipt, cost);
            else if (Scalar(tx, "SELECT 1 FROM charges WHERE receipt=$r AND attempt<>$a", ("a", attempt), ("r", receipt)) == null)
                Exec(tx, "UPDATE charges SET receipt=$r WHERE attempt=$a AND receipt IS NULL", ("a", attempt), ("r", receipt));
            else Exec(tx, "UPDATE circuit SET frozen=1");
        }
        Exec(tx, """
            UPDATE charges SET reason=$r, active=CASE WHEN $ended=1 THEN 0 ELSE active END,
                slot_until=CASE WHEN $ended=0 AND generation_max_seconds>0
                    THEN $observed + 1000 * generation_max_seconds ELSE slot_until END,
                slot_until_tick=CASE WHEN $ended=0 AND generation_max_seconds>0
                    THEN $tick + $frequency * generation_max_seconds ELSE slot_until_tick END, slot_boot=$boot,
                prompt_tokens=$i,completion_tokens=$o WHERE attempt=$a;
            UPDATE circuit SET frozen=1 WHERE $r='provider_model' OR EXISTS
                (SELECT 1 FROM charges WHERE attempt=$a AND ($i>input_bound OR $o>output_bound));
            """, ("r", reply.Reason), ("ended", reply.ResponseEnded), ("i", reply.InputTokens), ("o", reply.OutputTokens), ("a", attempt),
            ("observed", _clock.GetUtcNow().ToUnixTimeMilliseconds()), ("tick", _clock.GetTimestamp()),
            ("frequency", _clock.TimestampFrequency), ("boot", BootId));
        if (reply.Reason == "ok")
            Exec(tx, "UPDATE circuit SET failures=0,retry_at=0,probe=NULL WHERE retry_at=0 OR probe=$a", ("a", attempt));
        else
        {
            var now = _clock.GetUtcNow();
            var auth = reply.Reason == "provider_auth";
            Exec(tx, """
                UPDATE circuit SET failures=failures+1,
                    retry_at=CASE WHEN $auth OR failures>=1 OR probe=$a THEN MAX(retry_at,$until) ELSE retry_at END,
                    probe=CASE WHEN probe=$a THEN NULL ELSE probe END
                """, ("a", attempt), ("auth", auth), ("until", now.AddMinutes(auth ? 15 : 1).ToUnixTimeMilliseconds()));
        }
        tx.Commit();
    }

    /// <summary>For an authenticated billing importer only. It must verify provider, request ID,
    /// receipt, final RUB amount and tariff currency before calling. No HTTP endpoint exposes this method.</summary>
    public bool ReconcileVerified(Guid attemptId, string providerReceipt, decimal finalRub)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        var accepted = Settle(tx, attemptId.ToString("N"), providerReceipt, finalRub);
        if (accepted)
            Exec(tx, "UPDATE circuit SET probe=NULL WHERE probe=$a", ("a", attemptId.ToString("N")));
        tx.Commit();
        return accepted;
    }

    /// <summary>Trusted importer only. A provider-confirmed terminal generation frees a slot
    /// without releasing any money. The importer verifies the account, attempt ID and receipt.</summary>
    public bool ConfirmGenerationEndedVerified(Guid attemptId, string providerReceipt)
    {
        if (string.IsNullOrWhiteSpace(providerReceipt) || providerReceipt.Length > 200) return false;
        using var db = Open();
        using var tx = BeginChecked(db);
        using var update = Command(tx, """
            UPDATE charges SET active=0,receipt=$r
            WHERE attempt=$a AND sent IS NOT NULL AND (receipt IS NULL OR receipt=$r)
                AND NOT EXISTS(SELECT 1 FROM charges WHERE receipt=$r AND attempt<>$a)
            """, ("r", providerReceipt), ("a", attemptId.ToString("N")));
        var accepted = update.ExecuteNonQuery() == 1;
        if (accepted) Exec(tx, "UPDATE circuit SET probe=NULL WHERE probe=$a", ("a", attemptId.ToString("N")));
        tx.Commit();
        return accepted;
    }

    private bool Settle(SqliteTransaction tx, string attempt, string receipt, decimal rub)
    {
        if (string.IsNullOrWhiteSpace(receipt) || receipt.Length > 200 || rub < 0) return false;
        if (rub > long.MaxValue / (decimal)PilotRoutingSettings.UnitsPerRub)
        {
            Exec(tx, "UPDATE circuit SET frozen=1");
            return false;
        }
        var actual = (long)decimal.Ceiling(rub * PilotRoutingSettings.UnitsPerRub);
        using var query = Command(tx, "SELECT reserved,charged,receipt FROM charges WHERE attempt=$a AND sent IS NOT NULL", ("a", attempt));
        using var row = query.ExecuteReader();
        if (!row.Read()) return false;
        var upper = row.GetInt64(0);
        long? previous = row.IsDBNull(1) ? null : row.GetInt64(1);
        var previousReceipt = row.IsDBNull(2) ? null : row.GetString(2);
        row.Close();
        var usedElsewhere = Scalar(tx, "SELECT 1 FROM charges WHERE receipt=$r AND attempt<>$a", ("r", receipt), ("a", attempt)) != null;
        if (usedElsewhere || previousReceipt != null && previousReceipt != receipt || previous.HasValue && previous != actual)
        {
            Exec(tx, "UPDATE circuit SET frozen=1");
            return false;
        }
        if (previous.HasValue) return true;
        Exec(tx, """
            UPDATE charges SET charged=$c,receipt=$r,active=0,settled=$n WHERE attempt=$a;
            UPDATE circuit SET frozen=1 WHERE $c>$upper;
            """, ("a", attempt), ("c", actual), ("r", receipt), ("n", _clock.GetUtcNow().ToUnixTimeMilliseconds()), ("upper", upper));
        return true;
    }

    internal PilotModelResult Finish(string attempt, PilotModelResult result)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        if (!StoreResult(tx, attempt, result))
            result = JsonSerializer.Deserialize<PilotModelResult>((string)Scalar(tx,
                "SELECT result FROM operations WHERE attempt=$a", ("a", attempt))!)!;
        tx.Commit();
        return result;
    }

    private static bool StoreResult(SqliteTransaction tx, string attempt, PilotModelResult result)
    {
        using var c = Command(tx, "UPDATE operations SET result=$r,completed=$n WHERE attempt=$a AND result IS NULL",
            ("r", JsonSerializer.Serialize(result)), ("n", result.CompletedAt.ToUnixTimeMilliseconds()), ("a", attempt));
        return c.ExecuteNonQuery() == 1;
    }

    private void CheckPaths()
    {
        if (!Path.IsPathFullyQualified(_path ?? "") || !Path.IsPathFullyQualified(_witnessPath ?? "") ||
            Path.GetFullPath(_path!) == Path.GetFullPath(_witnessPath!))
            throw new IOException("Configure separate absolute LedgerPath and WitnessPath on independent persistent volumes.");
    }

    private SqliteConnection Open()
    {
        CheckPaths();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(_path!).AbsoluteUri, Mode = SqliteOpenMode.ReadWrite,
            Pooling = false, DefaultTimeout = 2, ForeignKeys = true
        }.ToString());
        try
        {
            db.Open();
            using var durability = db.CreateCommand();
            durability.CommandText = "ATTACH DATABASE $witness AS witness";
            durability.Parameters.AddWithValue("$witness", new Uri(_witnessPath!).AbsoluteUri + "?mode=rw");
            durability.ExecuteNonQuery();
            durability.Parameters.Clear();
            // Multi-file commits require on-disk rollback journals and durable sync on BOTH volumes.
            foreach (var schema in new[] { "main", "witness" })
            {
                durability.CommandText = $"PRAGMA {schema}.journal_mode";
                if (!Equals(durability.ExecuteScalar(), "delete")) throw new IOException("Pilot ledger and witness require DELETE journals.");
                durability.CommandText = $"PRAGMA {schema}.synchronous=EXTRA";
                durability.ExecuteNonQuery();
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    // SQLite's super-journal commits both heads and the business mutation as one transaction.
    // BEGIN IMMEDIATE serializes replicas. A restored main file cannot advance past the independent witness.
    private static SqliteTransaction BeginChecked(SqliteConnection db, bool readOnly = false)
    {
        var tx = db.BeginTransaction(deferred: readOnly);
        try
        {
            if (Scalar(tx, """
                SELECT 1 FROM main.ledger_head l JOIN witness.witness_head w
                    ON l.id=w.id AND l.lineage=w.lineage AND l.seq=w.seq WHERE l.id=1
                """) == null)
                throw new PilotLedgerMismatchException();
            if (!readOnly)
                Exec(tx, """
                    UPDATE main.ledger_head SET seq=seq+1 WHERE id=1;
                    UPDATE witness.witness_head SET seq=seq+1 WHERE id=1;
                    """);
            return tx;
        }
        catch { tx.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        var command = tx.Connection!.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in args) command.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
        return command;
    }

    private static void Exec(SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var c = Command(tx, sql, args);
        c.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var c = Command(tx, sql, args);
        return c.ExecuteScalar();
    }
}
