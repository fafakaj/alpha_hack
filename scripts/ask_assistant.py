"""Ручная проверка ИИ-ассистента: python scripts/ask_assistant.py [base_url]

Задаёт по одному типовому вопросу от каждой персоны и печатает режим (llm/rules), время, шаги и ответ.
"""

import json
import sys
import time
import urllib.request

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088").rstrip("/") + "/api/v1"
QUESTIONS = [
    ("165552601875", "Хватит ли денег на зарплату в ближайший месяц?"),
    ("6316159084", "Сколько дадут на 25 млн на тягачи?"),
    ("667013186014", "Где моя заявка?"),
    ("7704301663", "Почему мне отказали и что делать?"),
]


def ask(inn: str, question: str) -> None:
    body = json.dumps({"message": question, "history": []}).encode("utf-8")
    req = urllib.request.Request(f"{BASE}/companies/{inn}/assistant", data=body, headers={"Content-Type": "application/json"}, method="POST")
    started = time.time()
    with urllib.request.urlopen(req, timeout=300) as resp:
        reply = json.load(resp)
    print(f"Q: {question}")
    print(f"   [{reply['mode']} {reply.get('model') or ''}] {time.time() - started:.1f} c · шаги: {[s['label'] for s in reply['steps']]}")
    print(f"   {reply['text']}")
    print(f"   действия: {[a['label'] for a in reply['actions']]}\n")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    for inn, q in QUESTIONS[: int(sys.argv[2]) if len(sys.argv) > 2 else None]:
        ask(inn, q)
