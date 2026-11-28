using System.Globalization;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.External;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Polly.CircuitBreaker;

namespace AlfaVovremya.Infrastructure.Observability;

/// <summary>Сколько решений с таким исходом принял движок (AUTO) или аналитик (UNDERWRITER).</summary>
public sealed class DecisionCount
{
    public string Outcome { get; set; } = "";
    public string DecidedBy { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>Очередь одного вида: ждут, возраст самого старого, исчерпали повторы.</summary>
public sealed record OutboxQueue(OutboxKind Kind, int Pending, double OldestPendingAgeSeconds, int DeadLetters);

public sealed record OpsMetrics(
    IReadOnlyList<OutboxQueue> Queues,
    int StalledApplications,
    IReadOnlyList<KeyValuePair<string, int>> ApplicationsByStatus,
    IReadOnlyList<DecisionCount> Decisions,
    IReadOnlyList<KeyValuePair<string, CircuitState>> Circuits,
    IReadOnlyList<KeyValuePair<string, long>> AiBlockedByGate,
    IReadOnlyList<KeyValuePair<string, long>> AiAnswersByMode,
    LoanMetrics Loans,
    BusinessMetrics Business);

/// <summary>Продажи, агентский канал, автономия ИИ и размер данных.</summary>
public sealed record BusinessMetrics(
    IReadOnlyList<KeyValuePair<string, int>> OffersByStatus,
    int OffersControl,
    IReadOnlyList<KeyValuePair<string, int>> LoansByDelay,
    decimal Principal,
    IReadOnlyList<(string Gate, string Status, int Count)> DraftChecks,
    int DraftsWaitingClient,
    IReadOnlyList<(int Level, string Status, int Count)> AiActions,
    long DatabaseBytes,
    IReadOnlyList<KeyValuePair<string, long>> TableBytes,
    long DocumentBytes,
    int Documents,
    bool DocumentStoreUp,
    BucketUsage? Bucket = null);

public sealed class TableSize
{
    public string Name { get; set; } = "";
    public long Bytes { get; set; }
}

/// <summary>Портфель: кредиты по статусам, открытые сигналы, расхождения сверки.</summary>
public sealed record LoanMetrics(IReadOnlyList<KeyValuePair<string, int>> ByStatus, IReadOnlyList<KeyValuePair<string, int>> OpenSignals, int Discrepancies);

/// <summary>
/// Эксплуатационные метрики: всё, кроме предохранителей и счётчиков ИИ, считается по базе в момент запроса — так цифры
/// одинаковы у всех экземпляров API и не обнуляются при перезапуске.
/// </summary>
public sealed class OpsMetricsCollector(AppDbContext db, ExternalCircuits circuits, AiGateMetrics ai, TimeProvider clock, Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService? health = null, BucketUsageSampler? bucket = null)
{
    public async Task<OpsMetrics> CollectAsync(CancellationToken ct)
    {
        var pending = await db.Outbox.Where(m => m.ProcessedAt == null)
            .GroupBy(m => m.Kind).Select(g => new { g.Key, Count = g.Count(), Oldest = g.Min(m => m.CreatedAt) }).ToDictionaryAsync(g => g.Key, ct);
        // Dead letter — обработанное сообщение с ошибкой: повторы исчерпаны (OutboxWorker), очистка его не удаляет
        var deadLetters = await db.Outbox.Where(m => m.ProcessedAt != null && m.LastError != null)
            .GroupBy(m => m.Kind).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var now = clock.GetUtcNow();
        // Все виды, в том числе с нулём: ряд не должен появляться только вместе с первой проблемой
        var queues = Enum.GetValues<OutboxKind>().Select(kind => pending.TryGetValue(kind, out var p)
            ? new OutboxQueue(kind, p.Count, Math.Max(0, (now - p.Oldest).TotalSeconds), deadLetters.GetValueOrDefault(kind))
            : new OutboxQueue(kind, 0, 0, deadLetters.GetValueOrDefault(kind))).ToList();
        var stalled = await db.Applications.CountAsync(a => a.StalledAt != null, ct);
        var byStatus = await db.Applications.GroupBy(a => a.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        // Исход и автор решения лежат в jsonb паспорта решения (имена и значения — как в Json.Options); статусы пишем так же
        var decisions = await db.Database.SqlQuery<DecisionCount>($"""
            SELECT "Decision"->>'outcome' AS "Outcome", "Decision"->>'decidedBy' AS "DecidedBy", CAST(count(*) AS integer) AS "Count"
            FROM loan_applications WHERE "Decision" IS NOT NULL GROUP BY 1, 2 ORDER BY 1, 2
            """).ToListAsync(ct);
        return new OpsMetrics(
            queues,
            stalled,
            [.. byStatus.Select(s => KeyValuePair.Create(JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.Key.ToString()), s.Count)).OrderBy(s => s.Key, StringComparer.Ordinal)],
            decisions,
            circuits.Snapshot(),
            ai.BlockedByGate(),
            ai.AnswersByMode(),
            new LoanMetrics(
                [.. (await db.Loans.GroupBy(l => l.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(s => KeyValuePair.Create(JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.Key.ToString()), s.Count)).OrderBy(s => s.Key, StringComparer.Ordinal)],
                [.. (await db.Loans.SelectMany(l => l.Signals.Where(s => s.ResolvedAt == null).Select(s => s.Code)).GroupBy(c => c).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(s => KeyValuePair.Create(JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.Key.ToString()), s.Count)).OrderBy(s => s.Key, StringComparer.Ordinal)],
                await db.Loans.CountAsync(l => l.Discrepancy != null, ct)),
            await BusinessAsync(ct));
    }

    private static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private async Task<List<TableSize>> TableSizesAsync(CancellationToken ct)
    {
        if (!db.Database.IsSqlite())
            return await db.Database.SqlQuery<TableSize>($"""
                SELECT relname::text AS "Name", pg_total_relation_size(oid) AS "Bytes" FROM pg_class
                WHERE relkind = 'r' AND relnamespace = 'public'::regnamespace ORDER BY 2 DESC LIMIT 8
                """).ToListAsync(ct);

        // SQLite's bundled build has no dbstat. Measure stored payloads using the model's table and column names.
        static string Identifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
        var queries = db.Model.GetRelationalModel().Tables.Select(table =>
        {
            var lengths = table.Columns.Select(c => $"coalesce(octet_length({Identifier(c.Name)}),0)");
            var label = table.Name.Replace("'", "''");
            return $"SELECT '{label}' AS Name, coalesce(sum({string.Join("+", lengths)}),0) AS Bytes FROM {Identifier(table.Name)}";
        });
        var sql = string.Join(" UNION ALL ", queries) + " ORDER BY Bytes DESC LIMIT 8";
        return await db.Database.SqlQueryRaw<TableSize>(sql).ToListAsync(ct);
    }

    private async Task<BusinessMetrics> BusinessAsync(CancellationToken ct)
    {
        var offers = await db.BankOffers.GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var delays = await db.Loans.Where(l => l.Status != AlfaVovremya.Domain.Lending.LoanStatus.Closed).Select(l => new { l.DaysPastDue, l.PrincipalOutstanding }).ToListAsync(ct);
        var checks = await db.DraftChecks.GroupBy(c => new { c.Gate, c.Status }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var ai = await db.AiActions.GroupBy(a => new { a.Level, a.Status }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var tables = await TableSizesAsync(ct);
        return new BusinessMetrics(
            [.. Enum.GetValues<AlfaVovremya.Domain.Offers.OfferStatus>().Select(s => KeyValuePair.Create(Name(s), offers.FirstOrDefault(o => o.Key == s)?.Count ?? 0))],
            await db.BankOffers.CountAsync(o => o.Control, ct),
            [.. Enum.GetValues<AlfaVovremya.Domain.Lending.DelayBucket>().Select(b => KeyValuePair.Create(Name(b), delays.Count(l => AlfaVovremya.Domain.Lending.DelayBuckets.Of(l.DaysPastDue) == b)))],
            delays.Sum(l => l.PrincipalOutstanding),
            [.. checks.Select(c => (c.Key.Gate, Name(c.Key.Status), c.Count)).OrderBy(c => c.Item1, StringComparer.Ordinal)],
            await db.Applications.CountAsync(a => a.Status == AlfaVovremya.Domain.Applications.ApplicationStatus.AwaitingClient, ct),
            [.. ai.Select(a => (a.Key.Level, Name(a.Key.Status), a.Count)).OrderBy(a => a.Level)],
            db.Database.IsSqlite()
                ? await db.Database.SqlQuery<long>($"SELECT page_count * page_size AS \"Value\" FROM pragma_page_count(), pragma_page_size()").SingleAsync(ct)
                : await db.Database.SqlQuery<long>($"SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct),
            [.. tables.Select(t => KeyValuePair.Create(t.Name, t.Bytes))],
            await db.DocumentObjects.SumAsync(d => d.SizeBytes, ct),
            await db.DocumentObjects.CountAsync(ct),
            health is null || (await health.CheckHealthAsync(r => r.Name == "documents", ct)).Status == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy,
            bucket?.Latest);
    }
}

/// <summary>Текстовый формат Prometheus 0.0.4 — без клиентской библиотеки: метрик немного.</summary>
public static class PrometheusText
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    public static string Write(OpsMetrics m)
    {
        var text = new StringBuilder();
        Gauge(text, "alfa_outbox_pending", "Сообщения outbox, которые ждут обработки по видам (глубина очереди)", ByKind(m, q => q.Pending));
        Gauge(text, "alfa_outbox_oldest_pending_age_seconds", "Возраст самого старого необработанного сообщения outbox, с", ByKind(m, q => q.OldestPendingAgeSeconds));
        Gauge(text, "alfa_outbox_dead_letters", "Сообщения outbox, у которых исчерпаны повторы (dead letter)", ByKind(m, q => q.DeadLetters));
        Gauge(text, "alfa_applications_stalled", "Заявки, задержанные конвейером: ждут аналитика", [("", m.StalledApplications)]);
        Gauge(text, "alfa_applications", "Заявки по текущему статусу", [.. m.ApplicationsByStatus.Select(s => ($"status=\"{s.Key}\"", (double)s.Value))]);
        Gauge(text, "alfa_decisions", "Заявки с решением: исход и кто решил (auto — движок, underwriter — аналитик)",
            [.. m.Decisions.Select(d => ($"outcome=\"{d.Outcome}\",decided_by=\"{d.DecidedBy.ToLowerInvariant()}\"", (double)d.Count))]);
        Gauge(text, "alfa_external_circuit_state", "Предохранитель внешнего источника: 0 — замкнут, 1 — пробный запрос, 2 — разомкнут",
            [.. m.Circuits.Select(c => ($"source=\"{c.Key}\"", (double)StateValue(c.Value)))]);
        Gauge(text, "alfa_loans", "Кредиты по статусу", [.. m.Loans.ByStatus.Select(s => ($"status=\"{s.Key}\"", (double)s.Value))]);
        Gauge(text, "alfa_loan_signals_open", "Открытые ранние сигналы по кодам", [.. m.Loans.OpenSignals.Select(s => ($"code=\"{s.Key}\"", (double)s.Value))]);
        Gauge(text, "alfa_loan_discrepancies", "Кредиты, у которых остатки не сходятся с операциями (ежедневная сверка)", [("", m.Loans.Discrepancies)]);
        Gauge(text, "alfa_loans_by_delay", "Открытые кредиты по дням просрочки (корзины)", [.. m.Business.LoansByDelay.Select(d => ($"bucket=\"{d.Key}\"", (double)d.Value))]);
        Gauge(text, "alfa_loan_principal_rub", "Остаток основного долга портфеля, ₽", [("", (double)m.Business.Principal)]);
        Gauge(text, "alfa_offers", "Предложения банка по статусу", [.. m.Business.OffersByStatus.Select(o => ($"status=\"{o.Key}\"", (double)o.Value))]);
        Gauge(text, "alfa_offers_control", "Предложения контрольной группы: посчитаны, не показаны", [("", m.Business.OffersControl)]);
        Gauge(text, "alfa_draft_checks", "Проверки черновиков агентов по гейту и результату", [.. m.Business.DraftChecks.Select(c => ($"gate=\"{c.Gate}\",status=\"{c.Status}\"", (double)c.Count))]);
        Gauge(text, "alfa_drafts_waiting_client", "Заявки агентов, которые ждут подтверждения клиента", [("", m.Business.DraftsWaitingClient)]);
        Gauge(text, "alfa_ai_actions", "Действия ИИ по уровню автономии и решению человека", [.. m.Business.AiActions.Select(a => ($"level=\"{a.Level}\",status=\"{a.Status}\"", (double)a.Count))]);
        Gauge(text, "alfa_database_bytes", "Размер базы данных, байт", [("", m.Business.DatabaseBytes)]);
        Gauge(text, "alfa_table_bytes", "Размер крупнейших таблиц, байт (SQLite: объём значений)", [.. m.Business.TableBytes.Select(t => ($"table=\"{t.Key}\"", (double)t.Value))]);
        Gauge(text, "alfa_document_bytes", "Размер документов клиентов, байт", [("", m.Business.DocumentBytes)]);
        Gauge(text, "alfa_document_store_up", "Хранилище документов отвечает: 1 — да", [("", m.Business.DocumentStoreUp ? 1 : 0)]);
        var bucket = m.Business.Bucket;
        Gauge(text, "alfa_bucket_bytes", "Сумма размеров всех объектов S3, байт", bucket is null ? [] : [("", bucket.Bytes)]);
        Gauge(text, "alfa_bucket_objects", "Все объекты в бакете S3", bucket is null ? [] : [("", bucket.Objects)]);
        Gauge(text, "alfa_bucket_measured_timestamp_seconds", "Время последнего полного обхода S3, Unix-время", bucket is null ? [] : [("", bucket.MeasuredAt.ToUnixTimeSeconds())]);
        Gauge(text, "alfa_documents", "Документов клиентов", [("", m.Business.Documents)]);
        Counter(text, "alfa_ai_answers_total", "Ответы ассистента с запуска экземпляра: llm — текст модели, rules — ответ правил",
            [.. m.AiAnswersByMode.Select(a => ($"mode=\"{a.Key}\"", (double)a.Value))]);
        Counter(text, "alfa_ai_gate_blocked_total", "Ответы модели, которые не показали клиенту, по гейтам. Один ответ может нарушить несколько",
            [.. m.AiBlockedByGate.Select(g => ($"gate=\"{g.Key}\"", (double)g.Value))]);
        return text.ToString();
    }

    private static List<(string Labels, double Value)> ByKind(OpsMetrics m, Func<OutboxQueue, double> value) =>
        [.. m.Queues.Select(q => ($"kind=\"{JsonNamingPolicy.SnakeCaseLower.ConvertName(q.Kind.ToString())}\"", value(q)))];

    private static int StateValue(CircuitState state) => state switch
    {
        CircuitState.Closed => 0,
        CircuitState.HalfOpen => 1,
        _ => 2, // Open и Isolated: вызовы до источника не доходят
    };

    private static void Gauge(StringBuilder text, string name, string help, IReadOnlyList<(string Labels, double Value)> samples) =>
        Write(text, "gauge", name, help, samples);

    private static void Counter(StringBuilder text, string name, string help, IReadOnlyList<(string Labels, double Value)> samples) =>
        Write(text, "counter", name, help, samples);

    private static void Write(StringBuilder text, string type, string name, string help, IReadOnlyList<(string Labels, double Value)> samples)
    {
        text.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        text.Append("# TYPE ").Append(name).Append(' ').Append(type).Append('\n');
        foreach (var (labels, value) in samples)
        {
            text.Append(name);
            if (labels.Length > 0) text.Append('{').Append(labels).Append('}');
            text.Append(' ').Append(Math.Round(value, 3).ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
    }
}
