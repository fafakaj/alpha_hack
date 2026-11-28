using System.Text.Json;
using AlfaVovremya.Application.Collection;
using Microsoft.Data.Sqlite;

namespace AlfaVovremya.Infrastructure.Collection;

/// <summary>One pre-provisioned SQLite file on a durable volume shared by all model workers on the host.
/// Requests open it read/write without CREATE. Losing the volume must never mint a new budget.</summary>
public sealed class PilotModelLedger
{
    private readonly string? _path;
    private readonly TimeProvider _clock;

    public PilotModelLedger(string? path, TimeProvider clock)
    {
        _path = path;
        _clock = clock;
    }

    // Explicit operator action for a fresh pilot only. Restore the actual ledger on recovery.
    public void Initialize()
    {
        using var db = Open(create: true);
        using var tx = db.BeginTransaction();
        Exec(tx, """
            CREATE TABLE IF NOT EXISTS operations (
                deal TEXT NOT NULL, op TEXT NOT NULL, fingerprint TEXT NOT NULL,
                attempt TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL, task TEXT NOT NULL,
                created INTEGER NOT NULL, local_started INTEGER, result TEXT, completed INTEGER,
                PRIMARY KEY(deal,op));
            CREATE TABLE IF NOT EXISTS charges (
                attempt TEXT PRIMARY KEY REFERENCES operations(attempt), deal TEXT NOT NULL,
                day TEXT NOT NULL, reserved INTEGER NOT NULL, charged INTEGER,
                active INTEGER NOT NULL, reserved_at INTEGER NOT NULL, sent INTEGER, settled INTEGER, receipt TEXT UNIQUE,
                model TEXT NOT NULL, tariff TEXT NOT NULL, input_bound INTEGER NOT NULL,
                output_bound INTEGER NOT NULL, prompt_tokens INTEGER, completion_tokens INTEGER,
                reason TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS charges_day ON charges(day);
            CREATE INDEX IF NOT EXISTS charges_deal ON charges(deal);
            CREATE TABLE IF NOT EXISTS circuit (
                id INTEGER PRIMARY KEY CHECK(id=1), failures INTEGER NOT NULL DEFAULT 0,
                retry_at INTEGER NOT NULL DEFAULT 0, probe TEXT, frozen INTEGER NOT NULL DEFAULT 0);
            INSERT OR IGNORE INTO circuit(id) VALUES(1);
            """);
        tx.Commit();
    }

    internal sealed record Admission(string Attempt, string Reason, bool Paid = false,
        bool Owner = true, PilotModelResult? Previous = null);

    internal Admission Claim(PilotModelRequest r, string fingerprint, long reserve, int input, string? tariff,
        string reason, CancellationToken ct, PilotTermCandidate? rulesCandidate = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        var now = _clock.GetUtcNow();
        // A dead owner that never crossed MarkDispatch provably never called the adapter.
        // MarkDispatch uses the same writer lock and cannot revive an expired claim.
        Exec(tx, """
            UPDATE circuit SET probe=NULL WHERE probe IN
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
            var day = now.ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            reason = (string)Scalar(tx, """
                SELECT CASE
                  WHEN frozen=1 THEN 'billing_discrepancy'
                  WHEN retry_at>$n OR probe IS NOT NULL THEN 'circuit_open'
                  WHEN (SELECT COUNT(*) FROM charges WHERE deal=$d)>=6 THEN 'deal_limit'
                  WHEN (SELECT COUNT(*) FROM charges WHERE active=1)>=2 THEN 'external_busy'
                  WHEN (SELECT COALESCE(SUM(COALESCE(charged,reserved)),0) FROM charges
                        WHERE day=$day OR charged IS NULL)>$available THEN 'budget'
                  ELSE 'reserved' END FROM circuit WHERE id=1
                """, ("n", now.ToUnixTimeMilliseconds()), ("d", deal), ("day", day), ("available", PilotRoutingSettings.Budget - reserve))!;
            if (reason == "reserved")
            {
                Exec(tx, """
                    INSERT INTO charges(attempt,deal,day,reserved,active,reserved_at,model,tariff,input_bound,output_bound,reason)
                    VALUES($a,$d,$day,$r,1,$n,$m,$t,$i,$out,'dispatch_pending');
                    UPDATE circuit SET probe=$a WHERE retry_at>0;
                    """, ("a", attempt), ("d", deal), ("day", day), ("r", reserve), ("n", now.ToUnixTimeMilliseconds()),
                    ("m", PilotRoutingSettings.Model), ("t", tariff), ("i", input), ("out", PilotRoutingSettings.MaxOutput));
            }
        }
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        return new(attempt, reason, reason == "reserved");
    }

    internal bool MarkDispatch(string attempt, CancellationToken ct)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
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
        using var tx = db.BeginTransaction();
        Release(tx, attempt);
        tx.Commit();
    }

    private static void Release(SqliteTransaction tx, string attempt) =>
        Exec(tx, """
            UPDATE circuit SET probe=NULL WHERE probe=$a AND EXISTS
                (SELECT 1 FROM charges WHERE attempt=$a AND sent IS NULL);
            DELETE FROM charges WHERE attempt=$a AND sent IS NULL;
            """, ("a", attempt));

    internal void Record(string attempt, PilotProviderReply reply)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (reply.Receipt is { } receipt)
        {
            if (reply.CostRub is decimal cost) Settle(tx, attempt, receipt, cost);
            else if (Scalar(tx, "SELECT 1 FROM charges WHERE receipt=$r AND attempt<>$a", ("a", attempt), ("r", receipt)) == null)
                Exec(tx, "UPDATE charges SET receipt=$r WHERE attempt=$a AND receipt IS NULL", ("a", attempt), ("r", receipt));
            else Exec(tx, "UPDATE circuit SET frozen=1");
        }
        Exec(tx, """
            UPDATE charges SET reason=$r, active=CASE WHEN $ended=1 THEN 0 ELSE active END,
                prompt_tokens=$i,completion_tokens=$o WHERE attempt=$a;
            UPDATE circuit SET frozen=1 WHERE $r='provider_model' OR EXISTS
                (SELECT 1 FROM charges WHERE attempt=$a AND ($i>input_bound OR $o>output_bound));
            """, ("r", reply.Reason), ("ended", reply.ResponseEnded), ("i", reply.InputTokens), ("o", reply.OutputTokens), ("a", attempt));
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
        using var tx = db.BeginTransaction();
        var accepted = Settle(tx, attemptId.ToString("N"), providerReceipt, finalRub);
        if (accepted)
            Exec(tx, "UPDATE circuit SET probe=NULL WHERE probe=$a", ("a", attemptId.ToString("N")));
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
        using var tx = db.BeginTransaction();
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

    internal bool TryStartLocal(string attempt)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var c = Command(tx, "UPDATE operations SET local_started=$n WHERE attempt=$a AND result IS NULL AND local_started IS NULL",
            ("n", _clock.GetUtcNow().ToUnixTimeMilliseconds()), ("a", attempt));
        var started = c.ExecuteNonQuery() == 1;
        tx.Commit();
        return started;
    }

    private SqliteConnection Open(bool create = false)
    {
        if (string.IsNullOrWhiteSpace(_path) || !Path.IsPathFullyQualified(_path))
            throw new IOException("Pilot ledger path is unavailable.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path, Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false, DefaultTimeout = 2, ForeignKeys = true
        }.ToString());
        try
        {
            db.Open();
            using var durability = db.CreateCommand();
            durability.CommandText = "PRAGMA synchronous=FULL";
            durability.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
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
