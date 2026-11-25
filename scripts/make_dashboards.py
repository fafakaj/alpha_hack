"""Дашборды Grafana из одного описания: deploy/obs/grafana/dashboards/*.json. Запуск: python scripts/make_dashboards.py [--check]"""
import json
import pathlib
import sys

OUT = pathlib.Path(__file__).resolve().parent.parent / "deploy/obs/grafana/dashboards"

# Заголовок, единица, запросы (выражение, подпись), тип
DASH = {
    "tech": ("Техника", [
        ("Запросов в секунду по маршруту", "reqps", [('sum by (http_route) (rate(http_server_request_duration_seconds_count[2m]))', '{{http_route}}')]),
        ("p95 ответа API", "s", [('histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket[5m])))', 'p95')]),
        ("Ошибки 5xx, доля", "percentunit", [('sum(rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[5m])) / clamp_min(sum(rate(http_server_request_duration_seconds_count[5m])), 0.001)', '5xx')]),
        ("Очередь: ждут", "short", [('alfa_outbox_pending', '{{kind}}')]),
        ("Очередь: возраст самого старого", "s", [('alfa_outbox_oldest_pending_age_seconds', '{{kind}}')]),
        ("Dead letter", "short", [('alfa_outbox_dead_letters', '{{kind}}')]),
        ("Предохранители (2 — разомкнут)", "short", [('alfa_external_circuit_state', '{{source}}')]),
        ("Вызовы источников в секунду", "reqps", [('sum by (source, result) (rate(alfa_external_calls_total[2m]))', '{{source}} {{result}}')]),
        ("Размер БД и документов", "bytes", [('alfa_database_bytes', 'БД'), ('alfa_document_bytes', 'документы')]),
        ("Большие таблицы", "bytes", [('alfa_table_bytes', '{{table}}')]),
        ("Память процессов", "bytes", [('process_memory_usage_bytes or dotnet_process_memory_working_set_bytes', '{{service_name}}')]),
    ]),
    "applications": ("Заявки", [
        ("По статусам", "short", [('alfa_applications', '{{status}}')]),
        ("Решения", "short", [('alfa_decisions', '{{outcome}} {{decided_by}}')]),
        ("Доля решений без человека", "percentunit", [('sum(alfa_decisions{decided_by="auto"}) / clamp_min(sum(alfa_decisions), 1)', 'авто')]),
        ("Задержаны, ждут аналитика", "short", [('alfa_applications_stalled', 'заявок')]),
    ]),
    "agents": ("Агентский канал и ИИ", [
        ("Ждут подтверждения клиента", "short", [('alfa_drafts_waiting_client', 'заявок')]),
        ("Проверки черновиков", "short", [('alfa_draft_checks', '{{gate}} {{status}}')]),
        ("Действия ИИ", "short", [('alfa_ai_actions', 'уровень {{level}}: {{status}}')]),
        ("Ответы ассистента", "short", [('alfa_ai_answers_total', '{{mode}}')]),
        ("Срабатывания гейтов ответа", "short", [('alfa_ai_gate_blocked_total', '{{gate}}')]),
    ]),
    "portfolio": ("Портфель", [
        ("Кредиты по статусу", "short", [('alfa_loans', '{{status}}')]),
        ("Корзины просрочки", "short", [('alfa_loans_by_delay', '{{bucket}}')]),
        ("Остаток основного долга", "currencyRUB", [('alfa_loan_principal_rub', '₽')]),
        ("Открытые сигналы", "short", [('alfa_loan_signals_open', '{{code}}')]),
        ("Расхождения сверки", "short", [('alfa_loan_discrepancies', 'кредитов')]),
    ]),
    "sales": ("Продажи", [
        ("Предложения по статусу", "short", [('alfa_offers', '{{status}}')]),
        ("Контрольная группа", "short", [('alfa_offers_control', 'предложений')]),
        ("Отправлено → заявка", "percentunit", [('sum(alfa_offers{status=~"applied|disbursed|declined"}) / clamp_min(sum(alfa_offers{status=~"sent|viewed|applied|disbursed|declined|dismissed"}), 1)', 'доля')]),
    ]),
}


def dashboard(uid, title, panels):
    items = []
    for i, (name, unit, queries) in enumerate(panels):
        items.append({
            "id": i + 1, "type": "timeseries", "title": name, "datasource": {"type": "prometheus", "uid": "prom"},
            "gridPos": {"h": 8, "w": 12, "x": 12 * (i % 2), "y": 8 * (i // 2)},
            "fieldConfig": {"defaults": {"unit": unit, "min": 0}, "overrides": []},
            "targets": [{"expr": e, "legendFormat": l, "refId": chr(65 + k)} for k, (e, l) in enumerate(queries)],
        })
    return {"uid": f"alfa-{uid}", "title": f"Альфа Вовремя — {title}", "tags": ["alfa"], "timezone": "Europe/Moscow", "schemaVersion": 41, "refresh": "10s", "time": {"from": "now-1h", "to": "now"}, "panels": items}


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    bad = []
    for uid, (title, panels) in DASH.items():
        text = json.dumps(dashboard(uid, title, panels), ensure_ascii=False, indent=1) + "\n"
        path = OUT / f"{uid}.json"
        if "--check" in sys.argv:
            if not path.exists() or path.read_text() != text:
                bad.append(path.name)
        else:
            path.write_text(text)
    if bad:
        sys.exit(f"Дашборды не совпадают с описанием: {bad}. Запустите python scripts/make_dashboards.py")
    print("дашбордов:", len(DASH))
