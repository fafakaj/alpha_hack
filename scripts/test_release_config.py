"""Release checks that only require the Compose CLI."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class ReleaseTests(unittest.TestCase):
    def test_documented_tls_setup_uses_the_generated_policy_and_matching_key(self):
        with tempfile.TemporaryDirectory() as folder:
            private = subprocess.check_output(["python3", "deploy/storage/create-policy.py", folder],
                                              cwd=ROOT, text=True).strip()
            env = dict(PATH=os.environ["PATH"], HOME=os.environ["HOME"], VITE_PUBLIC_URL="https://public.example",
                       VITE_BANK_URL="https://bank.example", PUBLIC_TLS_DIR=folder, BANK_TLS_DIR=folder)
            services = json.loads(subprocess.check_output([
                "docker", "compose", "--env-file", ".env.example", "--env-file", private,
                "-f", "docker-compose.yml", "-f", "deploy/compose.tls.yml", "config", "--format", "json"
            ], env=env, cwd=ROOT))["services"]
            mount = next(m for m in services["storage"]["volumes"] if m["target"] == "/etc/seaweedfs/s3.json")
            policy = Path(mount["source"])
            self.assertEqual(policy.stat().st_mode & 0o777, 0o600)
            credentials = json.loads(policy.read_text())["identities"][0]["credentials"][0]
            api = services["api-client"]["environment"]
            self.assertTrue(credentials["accessKey"] == api["Documents__AccessKey"])
            self.assertTrue(credentials["secretKey"] == api["Documents__SecretKey"])

    def test_gateways_have_no_network_in_common_with_the_full_api(self):
        services = json.loads(subprocess.check_output(
            ["docker", "compose", "config", "--format", "json"], cwd=ROOT))["services"]
        for gateway in ("gateway-public", "gateway-bank"):
            self.assertTrue(services[gateway]["networks"].keys().isdisjoint(services["api"]["networks"]))

    def test_private_release_with_tls_and_ssh(self):
        with tempfile.TemporaryDirectory() as folder:
            private = Path(subprocess.check_output([
                "python3", "deploy/storage/create-policy.py", "--release", folder
            ], cwd=ROOT, text=True).strip())
            self.assertEqual(private.stat().st_mode & 0o777, 0o600)
            command = ["docker", "compose", "--env-file", ".env.example", "--env-file", str(private),
                       "-f", "docker-compose.yml", "-f", "deploy/compose.release.yml", "-f", "deploy/compose.tls.yml",
                       "-f", "deploy/compose.bank-ssh.yml", "--profile", "obs", "config", "--format", "json"]
            env = dict(PATH=os.environ["PATH"], HOME=os.environ["HOME"], VITE_PUBLIC_URL="https://public.example",
                       VITE_BANK_URL="https://bank.example", PUBLIC_TLS_DIR=folder, BANK_TLS_DIR=folder,
                       DEMO_ALLOW_RESET="true", DEMO_ALLOW_TIME_TRAVEL="true", VITE_DEMO="true")
            services = json.loads(subprocess.check_output(command, cwd=ROOT, env=env))["services"]
            self.assertEqual(services["migrator"]["environment"]["Demo__Seed"], "false")
            self.assertEqual(services["mock-external"]["environment"]["Seed__Synthesize"], "false")
            for role in ("api", "api-client", "api-agent", "api-bank"):
                settings = services[role]["environment"]
                for flag in ("AllowReset", "AllowTimeTravel", "AllowStatement"):
                    self.assertEqual(settings["Demo__" + flag], "false")
                self.assertEqual(settings["ClientAuth__DemoPassword"], "")
                passwords = [v for k, v in settings.items() if k.endswith("__Password")]
                self.assertEqual(len(set(passwords)), 6)
                self.assertTrue(all(len(v) >= 32 for v in passwords))
            for role in ("gateway-public", "gateway-bank", "gateway-integration"):
                args = services[role]["build"]["args"]
                self.assertEqual(args["VITE_DEMO"], "false")
                self.assertEqual(args["VITE_DEMO_CONTROLS"], "false")
                self.assertEqual(args["VITE_CLIENT_DEMO_PASSWORD"], "")
            env_files_missing = command[:4] + command[6:]
            failed = subprocess.run(env_files_missing, cwd=ROOT, env=env, capture_output=True)
            self.assertNotEqual(failed.returncode, 0)
