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
    IReadOnlyList<KeyValuePair<string, long>> AiAnswersByMode);

/// <summary>
/// Эксплуатационные метрики: всё, кроме предохранителей и счётчиков ИИ, считается по базе в момент запроса — так цифры
/// одинаковы у всех экземпляров API и не обнуляются при перезапуске.
/// </summary>
public sealed class OpsMetricsCollector(AppDbContext db, ExternalCircuits circuits, AiGateMetrics ai, TimeProvider clock)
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
            SELECT "Decision"->>'outcome' AS "Outcome", "Decision"->>'decidedBy' AS "DecidedBy", count(*)::int AS "Count"
            FROM loan_applications WHERE "Decision" IS NOT NULL GROUP BY 1, 2 ORDER BY 1, 2
            """).ToListAsync(ct);
        return new OpsMetrics(
            queues,
            stalled,
            [.. byStatus.Select(s => KeyValuePair.Create(JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.Key.ToString()), s.Count)).OrderBy(s => s.Key, StringComparer.Ordinal)],
            decisions,
            circuits.Snapshot(),
            ai.BlockedByGate(),
            ai.AnswersByMode());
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
