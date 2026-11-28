"""Проверяет эффективные настройки после наследования и применения Compose override."""
import json
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


class MigratorStartupTests(unittest.TestCase):
    # verifies: J7-R2
    def test_only_the_migrator_prepares_the_database_on_startup(self):
        expected = {"api", "api-client", "api-agent", "api-bank", "worker", "jobs", "migrator"}
        for override in ([], ["-f", "scripts/load/compose.load.yml"]):
            command = ["docker", "compose", "-f", "docker-compose.yml", *override, "--profile", "*",
                       "config", "--format", "json"]
            services = json.loads(subprocess.check_output(command, cwd=ROOT))["services"]
            hosts = {name for name, service in services.items() if service.get("build", {}).get("target") == "api"}
            self.assertTrue(expected <= hosts)
            for name in sorted(hosts):
                with self.subTest(override=override, service=name):
                    service = services[name]
                    env = service["environment"]
                    self.assertEqual(env["Database__MigrateOnStartup"], "false")
                    self.assertEqual(env["Demo__Seed"], "true" if name == "migrator" else "false")
                    if name == "migrator":
                        self.assertEqual(service["command"], ["--migrate"])
                        self.assertEqual(service["restart"], "no")
                        self.assertEqual(service["depends_on"]["storage-init"]["condition"], "service_completed_successfully")
                    else:
                        self.assertNotIn("--migrate", (service.get("command") or []) + (service.get("entrypoint") or []))
                        dependency = service["depends_on"]["migrator"]
                        self.assertEqual(dependency["condition"], "service_completed_successfully")
                        self.assertTrue(dependency.get("required", True))
