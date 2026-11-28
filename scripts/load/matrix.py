"""Три измерения для каждой пары реплик и объёма. Запускайте в выделенном Compose-проекте для нагрузки."""
import argparse
import json
import re
import statistics
import subprocess
import sys
import threading
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONFIG = ["-f", "docker-compose.yml", "-f", "scripts/load/compose.load.yml"]
METRICS = ["submit_p50_ms", "submit_p95_ms", "decision_p50_s", "decision_p95_s",
           "throughput_per_min", "cpu_mean_percent", "memory_peak_mib", "rate_limited_429"]


def output(args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def memory_mib(value):
    used = value.split("/")[0].strip()
    number, unit = re.fullmatch(r"([\d.]+)([a-zA-Z]+)", used).groups()
    return float(number) * {"B": 1 / 1048576, "KiB": 1 / 1024, "MiB": 1, "GiB": 1024}[unit]


def sample(containers, finished, readings, errors):
    while not finished.is_set():
        try:
            rows = [json.loads(row) for row in output(["docker", "stats", "--no-stream", "--format", "{{json .}}", *containers]).splitlines()]
            readings.append((sum(float(row["CPUPerc"].rstrip("%")) for row in rows),
                             sum(memory_mib(row["MemUsage"]) for row in rows)))
        except (OSError, subprocess.SubprocessError, ValueError, KeyError) as error:
            errors.append(str(error))
        finished.wait(5)


def main():
    # verifies: J7-R8
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", required=True, help="имя выделенного Compose-проекта")
    parser.add_argument("--env-file", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--parallel", type=int, default=20)
    parser.add_argument("--replicas", choices=["1+1", "1+2", "2+2"], help="одна топология для отдельного раннера")
    args = parser.parse_args()
    args.out.mkdir(exist_ok=True, parents=True)
    compose = ["docker", "compose", "--env-file", str(args.env_file.resolve()), "-p", args.project, *CONFIG]
    runs = []
    topologies = [tuple(map(int, args.replicas.split("+")))] if args.replicas else [(1, 1), (1, 2), (2, 2)]
    for clients, workers in topologies:
        subprocess.run([*compose, "up", "-d", "--no-build", "--wait", "--scale", f"api-client={clients}",
                        "--scale", f"worker={workers}", "gateway-public", "gateway-bank", "worker", "jobs"], cwd=ROOT, check=True)
        ports = [output([*compose, "port", name, "8080"]) for name in ("gateway-public", "gateway-bank")]
        if any(not port.startswith("127.0.0.1:") for port in ports):
            raise SystemExit("Для замеров укажите локальные адреса портов тестового Compose-проекта")
        containers = output([*compose, "ps", "-q", "--status", "running"]).splitlines()
        seed = output(["docker", "inspect", "--format", "{{range .Mounts}}{{println .Destination .Source}}{{end}}", output([*compose, "ps", "-q", "mock-external"])])
        if not any(line.startswith("/app/seed/personas.json ") and line.endswith("/scripts/load/personas.load.json") for line in seed.splitlines()):
            raise SystemExit("В проекте не подключена выборка нагрузочного теста")
        for count in (200, 1000):
            for trial in (1, 2, 3):
                name = f"{clients}api-{workers}worker-{count}-{trial}"
                path = args.out / (name + ".json")
                if path.exists() and json.loads(path.read_text()).get("memory_peak_mib") is not None:
                    runs.append(json.loads(path.read_text()))
                    continue
                print(name, flush=True)
                stop = threading.Event()
                readings, errors = [], []
                sampler = threading.Thread(target=sample, args=(containers, stop, readings, errors))
                sampler.start()
                try:
                    subprocess.run([sys.executable, "scripts/load_test.py", "run", "http://" + ports[0],
                                    "--bank-url", "http://" + ports[1], "--count", str(count),
                                    "--parallel", str(args.parallel), "--timeout", "1800", "--reset", "--out", str(path.resolve())],
                                   cwd=ROOT, check=True)
                finally:
                    stop.set()
                    sampler.join()
                if not readings:
                    raise RuntimeError(f"Нет измерений docker stats: {errors[:1]}")
                data = json.loads(path.read_text())
                data.update(clients=clients, workers=workers, trial=trial, cpu_mean_percent=round(statistics.mean(r[0] for r in readings), 1),
                            memory_peak_mib=round(max(r[1] for r in readings), 1), resource_samples=len(readings))
                path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n")
                runs.append(data)
    summary = []
    for c, w, count in sorted({(r["clients"], r["workers"], r["applications"]) for r in runs}):
        group = [r for r in runs if (r["clients"], r["workers"], r["applications"]) == (c, w, count)]
        summary.append(dict(clients=c, workers=w, count=count, trials=len(group),
                            **{metric: statistics.median(r[metric] for r in group) for metric in METRICS}))
    (args.out / "medians.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n")


if __name__ == "__main__":
    main()
