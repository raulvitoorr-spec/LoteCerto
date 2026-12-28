"""Verify that removing a named account invalidates its existing session."""
import json
import os
from pathlib import Path
import subprocess
import time
import unittest
from urllib.error import URLError

from test_access import Client

ROOT = Path(__file__).resolve().parents[2]


def recreate(accounts):
    env = {**os.environ, "STOCK_ACCOUNTS_JSON": accounts}
    subprocess.run(["docker", "compose", "up", "-d", "--no-deps", "--force-recreate", "api"],
                   cwd=ROOT, env=env, check=True, timeout=120)
    probe = Client()
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        try:
            if probe.call("/health/ready")[0] == 200:
                return
        except (TimeoutError, ConnectionError, URLError):
            pass
        time.sleep(0.4)
    raise AssertionError("A API não ficou pronta após recriar o container.")


@unittest.skipUnless(os.getenv("TEST_RECONFIGURE_ACCOUNTS") == "1",
                     "Habilite apenas na stack descartável de testes.")
class SessionRevocation(unittest.TestCase):
    def test_removed_account_loses_access_after_restart(self):
        original = os.environ["STOCK_ACCOUNTS_JSON"]
        username = os.environ["STOCK_PICKER_USER"]
        operator = Client()
        picker = Client()
        self.assertEqual(204, operator.login(os.environ["STOCK_OPERATOR_USER"], os.environ["STOCK_OPERATOR_PASSWORD"]))
        self.assertEqual(204, picker.login(username, os.environ["STOCK_PICKER_PASSWORD"]))
        self.assertEqual(200, picker.call("/api/lots")[0])

        without_picker = json.dumps([account for account in json.loads(original) if account["username"] != username])
        try:
            recreate(without_picker)
            self.assertEqual(401, picker.call("/api/lots")[0])
            self.assertEqual(200, operator.call("/api/lots")[0])
            self.assertEqual(401, picker.login(username, os.environ["STOCK_PICKER_PASSWORD"]))
        finally:
            recreate(original)

