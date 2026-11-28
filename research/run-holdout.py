"""Отправляет локальной Qwen только описание до решения, печатает фактические ответы в JSON."""
import json
import os
from pathlib import Path
from urllib.request import Request, urlopen

base = os.environ.get("PUBLISHED_CASE_OLLAMA_URL", "http://127.0.0.1:11434/").rstrip("/")
cards = json.loads(Path(__file__).with_name("holdout-cards.json").read_text())
instruction = (
    "Ты консультируешь кредитного специалиста по работе с малым бизнесом в России. "
    "Используй только известные на этот момент факты. Коротко по-русски ответь на три вопроса. "
    "Чей сейчас ход? Какое одно действие уместно дальше? Какого одного факта не хватает? "
    "Если у действия несколько возможных вариантов, можешь их назвать. /no_think"
)
results = []
for card in cards:
    payload = {
        "model": "qwen3:4b-instruct",
        "stream": False,
        "options": {"temperature": 0, "seed": 42, "num_predict": 380},
        "messages": [
            {"role": "system", "content": instruction},
            {"role": "user", "content": card["cut"]},
        ],
    }
    request = Request(base + "/api/chat", json.dumps(payload).encode(), {"Content-Type": "application/json"})
    with urlopen(request, timeout=100) as response:
        data = json.load(response)
    results.append({"id": card["id"], "model": data["model"], "answer": data["message"]["content"],
                    "done_reason": data.get("done_reason"), "created_at": data["created_at"]})
print(json.dumps(results, ensure_ascii=False, indent=2))
