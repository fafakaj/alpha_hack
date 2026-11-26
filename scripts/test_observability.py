"""Локальная проверка правил релиза с настоящим Prometheus и тестовым получателем."""
import json
import math
import os
import queue
import subprocess
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


class ObservabilityTests(unittest.TestCase):
    # verifies: J12-R1
    def test_stack_is_optional_and_grafana_uses_the_bank_gateway(self):
        command = ["docker", "compose", "config", "--format", "json"]
        default = json.loads(subprocess.check_output(command, cwd=ROOT))["services"]
        profile = json.loads(subprocess.check_output(command[:2] + ["--profile", "obs"] + command[2:], cwd=ROOT))["services"]
        stack = {"collector", "prometheus", "tempo", "loki", "grafana"}
        self.assertFalse(stack.intersection(default))
        self.assertTrue(stack <= profile.keys())
        self.assertFalse(profile["grafana"].get("ports"))
        self.assertTrue(bool(profile["grafana"]["environment"].get("GF_SECURITY_ADMIN_PASSWORD")))
        gateway = ROOT / "frontend/gateway"
        self.assertIn("proxy_pass $grafana", (gateway / "bank.conf").read_text())
        self.assertNotIn("proxy_pass $grafana", (gateway / "public.conf").read_text())

    # verifies: J12-R7
    def test_recorded_pilot_window_against_latency_targets(self):
        data = json.loads((ROOT / "docs/jury/raw/J12-server.json").read_text())
        http = data["http"]
        self.assertGreater(http["requestsExtrapolated"], 0)
        self.assertEqual(http["windowSeconds"], 300)
        self.assertGreaterEqual(http["httpAvailabilityPercent"], 99.5)
        self.assertLessEqual(http["p95Ms"], 300)
        times = sorted(data["automaticDecisions"]["seconds"])
        p95 = times[math.ceil(.95 * len(times)) - 1]
        self.assertEqual(p95, data["automaticDecisions"]["p95Seconds"])
        self.assertLessEqual(p95, 10)

    # verifies: J12-R6
    def test_prometheus_delivers_dead_letter_to_receiver(self):
        received = queue.Queue()

        class Receiver(BaseHTTPRequestHandler):
            def do_GET(self):
                if self.path != "/metrics":
                    return self.send_error(404)
                self.send_response(200)
                self.send_header("Content-Type", "text/plain; version=0.0.4; charset=utf-8")
                self.end_headers()
                self.wfile.write(b'alfa_outbox_dead_letters{kind="pipeline"} 1\n')

            def do_POST(self):
                if self.path != "/api/v2/alerts":
                    return self.send_error(404)
                for alert in json.loads(self.rfile.read(int(self.headers["Content-Length"]))):
                    received.put(alert)
                self.send_response(200)
                self.end_headers()

            def log_message(self, *args):
                pass

        with ThreadingHTTPServer(("127.0.0.1", 0), Receiver) as server, tempfile.TemporaryDirectory() as directory:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            self.addCleanup(thread.join, 2)
            self.addCleanup(server.shutdown)
            address = f"127.0.0.1:{server.server_port}"
            config = Path(directory) / "prometheus.yml"
            targets = [{"targets": [address]}]
            config.write_text(json.dumps({
                "global": {"scrape_interval": "1s", "evaluation_interval": "1s"},
                "rule_files": [str(ROOT / "deploy/obs/alerts.yml")],
                "scrape_configs": [{"job_name": "alfa", "static_configs": targets}],
                "alerting": {"alertmanagers": [{"static_configs": targets}]},
            }))
            command = [os.getenv("PROMETHEUS", "prometheus"), f"--config.file={config}",
                       "--web.listen-address=127.0.0.1:0", f"--storage.tsdb.path={directory}/data"]
            with subprocess.Popen(command, stdout=subprocess.DEVNULL) as process:
                try:
                    alert = received.get(timeout=60)
                    self.assertEqual(alert["labels"], {"alertname": "DeadLetter", "kind": "pipeline", "severity": "page"})
                    self.assertEqual(alert["annotations"]["runbook"], "docs/observability.md#deadletter")
                    self.assertIn("pipeline", alert["annotations"]["summary"])
                    print(json.dumps({"labels": alert["labels"], "annotations": alert["annotations"]}, ensure_ascii=False))
                finally:
                    process.terminate()
                    process.wait(timeout=10)
