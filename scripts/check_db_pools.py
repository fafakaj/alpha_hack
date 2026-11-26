"""Запускает нагрузку на Compose и измеряет клиентские соединения в той же PostgreSQL."""
import json
import re
import subprocess
import sys
import time

COMPOSE = ["docker", "compose"]


def configured_pools():
    config = json.loads(subprocess.check_output(COMPOSE + ["config", "--format", "json"]))
    budget = {}
    for name, service in config["services"].items():
        env = service.get("environment", {})
        connection = env.get("ConnectionStrings__Postgres")
        if connection is None or name == "migrator":
            continue
        count = len(subprocess.check_output(COMPOSE + ["ps", "--status", "running", "-q", name]).splitlines())
        if count == 0:
            raise ValueError(f"Процесс {name} остановлен")
        match = re.search(r"(?:^|;)\s*Maximum Pool Size\s*=\s*(\d+)", connection, re.I)
        if not match:
            raise ValueError(f"Не указан предел пула для {name}")
        budget[name] = count * int(match[1])
    if not budget:
        raise ValueError("В конфигурации нет работающих процессов с пулом PostgreSQL")
    return budget


def sample():
    sql = """SELECT current_setting('max_connections')::int,
             count(*) FILTER (WHERE backend_type = 'client backend' AND pid <> pg_backend_pid())
             FROM pg_stat_activity"""
    values = subprocess.check_output(COMPOSE + ["exec", "-T", "postgres", "psql", "-XAt", "-U", "alfa", "-d", "alfa",
                                               "-c", sql], text=True).strip()
    limit, connected = map(int, values.split("|"))
    return limit, connected


# verifies: J7-R9
def run(command):
    pools = configured_pools()
    limit, _ = sample()
    budget = sum(pools.values())
    if budget >= limit:
        raise ValueError(f"Сумма пулов {budget} достигает лимита PostgreSQL {limit}")
    peak = samples = 0
    with subprocess.Popen(command) as load:
        try:
            while load.poll() is None:
                _, active = sample()
                peak = max(peak, active)
                samples += 1
                time.sleep(1)
        finally:
            if load.poll() is None:
                load.terminate()
    print(f"Пулы по процессам: {pools}, сумма {budget}, max_connections {limit}, пик {peak}, замеров {samples}", flush=True)
    if not 0 < peak < limit:
        raise ValueError("Под нагрузкой ожидались клиентские соединения ниже лимита сервера")
    return load.returncode


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Передайте команду нагрузки, например pytest tests/e2e -n 4")
    sys.exit(run(sys.argv[1:]))
