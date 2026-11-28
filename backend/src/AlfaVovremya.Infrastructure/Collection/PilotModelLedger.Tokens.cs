using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AlfaVovremya.Infrastructure.Collection;

public sealed partial class PilotModelLedger
{
    private static void InitializeTokens(SqliteTransaction tx) => Exec(tx, """
        CREATE TABLE token_attempts (
            attempt TEXT NOT NULL REFERENCES operations(attempt), route TEXT NOT NULL,
            deal TEXT NOT NULL, day TEXT NOT NULL, reserved INTEGER NOT NULL CHECK(reserved>0),
            used INTEGER CHECK(used>=0), PRIMARY KEY(attempt,route));
        CREATE INDEX tokens_deal ON token_attempts(deal);
        CREATE INDEX tokens_day ON token_attempts(day);
        INSERT INTO token_attempts
            SELECT attempt,'paid',deal,day,input_bound+output_bound,
                CASE WHEN charged IS NOT NULL THEN prompt_tokens+completion_tokens END
            FROM charges;
        INSERT INTO token_attempts SELECT attempt,'local',deal,
            strftime('%Y-%m-%d',local_started/1000,'unixepoch','+3 hours'),2320,NULL
            FROM operations WHERE local_started IS NOT NULL;
        PRAGMA main.user_version=1;
        """);

    private static string? ReserveTokens(SqliteTransaction tx, string attempt, string route, string day,
        int input, int dealLimit, int dailyLimit)
    {
        if (input is <= 0 or > PilotRoutingSettings.MaxInput ||
            dealLimit is < 0 or > PilotRoutingSettings.MaxDealTokens ||
            dailyLimit is < 0 or > PilotRoutingSettings.MaxDailyTokens) return "invalid_token_limit";
        var reserve = input + PilotRoutingSettings.MaxOutput;
        var deal = (string)Scalar(tx, "SELECT deal FROM operations WHERE attempt=$a", ("a", attempt))!;
        var dealUsed = Convert.ToInt64(Scalar(tx, """
            SELECT coalesce(sum(coalesce(used,reserved)),0) FROM token_attempts WHERE deal=$d
            """, ("d", deal)));
        if (dealUsed + reserve > dealLimit) return "deal_token_limit";
        var dailyUsed = Convert.ToInt64(Scalar(tx, """
            SELECT coalesce(sum(coalesce(used,reserved)),0) FROM token_attempts WHERE day=$day OR used IS NULL
            """, ("day", day)));
        if (dailyUsed + reserve > dailyLimit) return "daily_token_limit";
        Exec(tx, """
            INSERT INTO token_attempts(attempt,route,deal,day,reserved) VALUES($a,$r,$d,$day,$n)
            """, ("a", attempt), ("r", route), ("d", deal), ("day", day), ("n", reserve));
        return null;
    }

    internal string? TryStartLocal(string attempt, int input, int dealLimit, int dailyLimit)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        var now = _clock.GetUtcNow();
        using var update = Command(tx, """
            UPDATE operations SET local_started=$n WHERE attempt=$a AND result IS NULL AND local_started IS NULL
            """, ("n", now.ToUnixTimeMilliseconds()), ("a", attempt));
        if (update.ExecuteNonQuery() != 1) return "local_already_started";
        var day = now.ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var denial = ReserveTokens(tx, attempt, "local", day, input, dealLimit, dailyLimit);
        if (denial == null) tx.Commit();
        return denial;
    }

    private static void RecordTokens(SqliteTransaction tx, string attempt, string route, PilotProviderReply reply)
    {
        if (reply.ResponseEnded && reply.InputTokens is int input && reply.OutputTokens is int output)
            Exec(tx, "UPDATE token_attempts SET used=$n WHERE attempt=$a AND route=$r AND used IS NULL",
                ("n", (long)input + output), ("a", attempt), ("r", route));
    }

    // Operator supplies independently verified usage. Conflicting or replayed reports cannot free more tokens.
    public bool ReconcileTokensVerified(Guid attempt, string route, int input, int output)
    {
        if (route is not ("paid" or "local") || input < 0 || output < 0) return false;
        using var db = Open();
        using var tx = BeginChecked(db);
        using var update = Command(tx, """
            UPDATE token_attempts SET used=$n WHERE attempt=$a AND route=$r AND (used IS NULL OR used=$n)
              AND (route='local' OR EXISTS (SELECT 1 FROM charges WHERE attempt=$a AND sent IS NOT NULL))
            """, ("n", (long)input + output), ("a", attempt.ToString("N")), ("r", route));
        var accepted = update.ExecuteNonQuery() == 1;
        tx.Commit();
        return accepted;
    }

    internal void RecordLocal(string attempt, PilotProviderReply reply)
    {
        using var db = Open();
        using var tx = BeginChecked(db);
        RecordTokens(tx, attempt, "local", reply);
        tx.Commit();
    }
}
