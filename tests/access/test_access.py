"""HTTP tests for the opt-in authenticated Compose mode."""
from http.cookiejar import CookieJar
import json
import os
import time
import unittest
from urllib.error import HTTPError, URLError
from urllib.request import build_opener, HTTPCookieProcessor, Request
from uuid import uuid4

BASE = os.getenv("BASE_URL", "http://127.0.0.1:8080")


class Client:
    def __init__(self):
        self.opener = build_opener(HTTPCookieProcessor(CookieJar()))
        self.token = None

    def call(self, path, method="GET", data=None, key=None, csrf=True):
        headers = {"Content-Type": "application/json"}
        if key:
            headers["Idempotency-Key"] = key
        if csrf and self.token:
            headers["X-CSRF-TOKEN"] = self.token
        body = json.dumps(data).encode() if data is not None else None
        try:
            response = self.opener.open(Request(BASE + path, data=body, headers=headers, method=method), timeout=8)
        except HTTPError as error:
            response = error
        with response:
            raw = response.read()
            payload = json.loads(raw) if raw and "json" in response.headers.get("Content-Type", "") else raw
            return response.status, payload

    def session(self):
        status, session = self.call("/api/session")
        assert status == 200
        assert session["required"]
        self.token = session["token"]
        return session

    def login(self, role, password):
        self.session()
        return self.call("/api/session/login", "POST", {"account": role, "password": password})[0]


class ProtectedAccess(unittest.TestCase):
    def wait_for(self, callback):
        until = time.monotonic() + 120
        while time.monotonic() < until:
            try:
                value = callback()
                if value:
                    return value
            except (TimeoutError, URLError, ConnectionError):
                pass
            time.sleep(0.4)
        self.fail("O estado esperado não ficou disponível.")

    def test_authentication_permissions_csrf_and_logout(self):
        operator_password = os.environ["STOCK_OPERATOR_PASSWORD"]
        picker_password = os.environ["STOCK_PICKER_PASSWORD"]
        operator = Client()
        picker = Client()
        self.wait_for(lambda: operator.call("/health/ready")[0] == 200)
        self.assertEqual(401, operator.call("/api/lots")[0])
        self.assertIsNone(operator.session()["user"])
        self.assertEqual(400, operator.call("/api/session/login", "POST", {
            "account": "estoque", "password": operator_password
        }, csrf=False)[0])
        self.assertEqual(401, operator.login("estoque", "senha-invalida"))
        self.assertEqual(204, operator.login("estoque", operator_password))
        self.assertEqual("estoque", operator.session()["user"])
        self.assertEqual(204, picker.login("expedicao", picker_password))
        self.assertEqual("expedicao", picker.session()["user"])

        new_lot = {"sku": "ACL-60", "batch": "ACL-" + uuid4().hex[:8],
                   "product": "Lote protegido", "tone": "T01", "caliber": "C01",
                   "location": "C-90", "boxes": 9}
        self.assertEqual(403, picker.call("/api/lots", "POST", new_lot)[0])
        self.assertEqual(400, operator.call("/api/lots", "POST", new_lot, csrf=False)[0])
        status, lot = operator.call("/api/lots", "POST", new_lot)
        self.assertEqual(201, status, lot)
        self.assertEqual(200, picker.call(f"/api/lots/{lot['id']}")[0])

        key = str(uuid4())
        self.assertEqual(201, operator.call("/api/reservations", "POST", {
            "lotId": lot["id"], "orderNumber": "ACL-TESTE", "boxes": 2
        }, key)[0])
        reservation = f"/api/reservations/{key}"
        self.wait_for(lambda: picker.call(reservation)[1].get("status") == "ready")
        self.assertEqual(403, picker.call(reservation + "/cancel", "POST")[0])
        self.assertEqual(204, picker.call(reservation + "/collect", "POST")[0])
        self.assertEqual("collected", operator.call(reservation)[1]["status"])
        self.assertEqual(204, picker.call("/api/session/logout", "POST")[0])
        self.assertEqual(401, picker.call(reservation)[0])

