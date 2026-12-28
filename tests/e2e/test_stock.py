"""Black-box checks against the actual Compose stack. Use disposable demo data."""
from base64 import b64encode
import concurrent.futures
import json
import os
from pathlib import Path
import subprocess
import threading
import time
import unittest
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import Request, urlopen
from uuid import uuid4

BROKER = "http://localhost:" + os.getenv("RABBIT_UI_PORT", "15672")
ROOT = Path(__file__).resolve().parents[2]
BASE = os.getenv("BASE_URL", "http://localhost:" + os.getenv("API_PORT", "8080"))


def call(path, method="GET", body=None, key=None):
    headers = {"Content-Type": "application/json"}
    if key is not None:
        headers["Idempotency-Key"] = key
    encoded = json.dumps(body).encode() if body is not None else None
    request = Request(BASE + path, data=encoded, headers=headers, method=method)
    try:
        response = urlopen(request, timeout=10)
    except HTTPError as error:
        response = error
    with response:
        raw = response.read()
        value = json.loads(raw) if raw and "json" in response.headers.get("Content-Type", "") else raw
        return response.status, value


def eventually(check, timeout=90):
    until = time.monotonic() + timeout
    last_error = None
    while time.monotonic() < until:
        try:
            value = check()
            if value:
                return value
        except (URLError, TimeoutError, ConnectionError) as error:
            last_error = error
        time.sleep(0.75)
    raise AssertionError(f"Condição não atingida em {timeout}s. Último erro: {last_error}")


def compose(*args):
    subprocess.run(["docker", "compose", *args], cwd=ROOT, check=True, timeout=120)


class StockE2E(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        eventually(lambda: call("/health/ready")[0] == 200, timeout=180)

    def lot(self, batch):
        status, lots = call("/api/lots?" + urlencode({"batch": batch}))
        self.assertEqual(200, status)
        self.assertEqual(1, len(lots), lots)
        return lots[0]

    def reserve(self, lot, boxes, key=None, order="OBRA-142"):
        return call("/api/reservations", "POST", {
            "lotId": lot["id"], "boxes": boxes, "orderNumber": order,
        }, key)

    def state(self, key, desired):
        status, reservation = call(f"/api/reservations/{key}")
        self.assertEqual(200, status, reservation)
        return reservation if reservation["status"] == desired else None

    def parallel_reservations(self, lot, boxes, keys):
        barrier = threading.Barrier(len(keys))

        def send(key):
            barrier.wait(timeout=10)
            return self.reserve(lot, boxes, key)

        with concurrent.futures.ThreadPoolExecutor(max_workers=len(keys)) as pool:
            return list(pool.map(send, keys))

    def test_01_filter_by_sku_tone_and_caliber(self):
        status, items = call("/api/lots?sku=urb-9090&tone=t02&caliber=c04")
        self.assertEqual(200, status)
        self.assertEqual(["LT-26041"], [item["batch"] for item in items])

    def test_02_reserve_pick_and_collect(self):
        lot = self.lot("LT-26055")
        key = str(uuid4())
        status, reservation = self.reserve(lot, 2, key)
        self.assertEqual(201, status, reservation)
        self.assertEqual(key, reservation["id"])
        picking = eventually(lambda: self.state(key, "ready"))
        self.assertEqual(lot["location"], picking["location"])
        self.assertEqual(lot["batch"], picking["batch"])

        self.assertEqual(204, call(f"/api/reservations/{key}/collect", "POST")[0])
        self.assertEqual(204, call(f"/api/reservations/{key}/collect", "POST")[0])
        self.assertTrue(self.state(key, "collected"))
        status, rows = call("/api/reservations")
        self.assertEqual(200, status, rows)
        self.assertIn(key, [row["id"] for row in rows if row["status"] == "collected"])
        status, filtered = call("/api/reservations?orderNumber=obra-142&status=collected")
        self.assertEqual(200, status, filtered)
        self.assertIn(key, [row["id"] for row in filtered])
        self.assertTrue(all(row["status"] == "collected" for row in filtered))
        self.assertEqual(lot["availableBoxes"] - 2, self.lot(lot["batch"])["availableBoxes"])

    def test_03_same_key_under_concurrency_only_reserves_once(self):
        lot = self.lot("LT-26058")
        key = str(uuid4())
        attempts = self.parallel_reservations(lot, 2, (key, key))
        self.assertEqual([200, 201], sorted(code for code, _ in attempts), attempts)
        self.assertTrue(all(data["id"] == key for _, data in attempts))
        self.assertEqual(409, self.reserve(lot, 3, key)[0])
        self.assertEqual(lot["availableBoxes"] - 2, self.lot(lot["batch"])["availableBoxes"])
        eventually(lambda: self.state(key, "ready"))

    def test_04_two_orders_race_for_the_last_boxes(self):
        lot = self.lot("LT-26072")
        self.assertGreater(lot["availableBoxes"], 0, "Use um banco de demonstração novo.")
        keys = (str(uuid4()), str(uuid4()))
        attempts = self.parallel_reservations(lot, lot["availableBoxes"], keys)
        self.assertEqual([201, 409], sorted(code for code, _ in attempts), attempts)
        self.assertEqual(0, self.lot(lot["batch"])["availableBoxes"])
        winner = next(key for key, result in zip(keys, attempts) if result[0] == 201)
        loser = next(key for key, result in zip(keys, attempts) if result[0] == 409)
        self.assertEqual(404, call(f"/api/reservations/{loser}")[0])
        eventually(lambda: self.state(winner, "ready"))

    def test_05_outbox_recovers_after_broker_outage(self):
        lot = self.lot("LT-26063")
        key = str(uuid4())
        compose("stop", "rabbit")
        try:
            self.assertEqual(200, call("/health/ready")[0])
            status, data = self.reserve(lot, 1, key)
            self.assertEqual(201, status, data)
            self.assertTrue(self.state(key, "queued"))
            self.assertGreaterEqual(call("/api/summary")[1]["pending"], 1)
            self.assertEqual(409, call(f"/api/reservations/{key}/collect", "POST")[0])
        finally:
            compose("start", "rabbit")

        eventually(lambda: self.state(key, "ready"))
        eventually(lambda: call("/api/summary")[1]["pending"] == 0)
        self.assertEqual(lot["availableBoxes"] - 1, self.lot(lot["batch"])["availableBoxes"])

    def test_06_invalid_request_does_not_decrease_stock(self):
        lot = self.lot("LT-26041")
        self.assertEqual(400, self.reserve(lot, 1)[0])
        self.assertEqual(400, self.reserve(lot, 0, str(uuid4()))[0])
        self.assertEqual(400, self.reserve(lot, 1, str(uuid4()), "inválido")[0])
        self.assertEqual(lot["availableBoxes"], self.lot(lot["batch"])["availableBoxes"])


    def test_07_invalid_event_reaches_dead_letter_queue(self):
        def management(path, method="GET", body=None):
            password = os.getenv("RABBIT_PASSWORD", "lotecerto-local")
            auth = b64encode(("lotecerto:" + password).encode()).decode()
            data = json.dumps(body).encode() if body is not None else None
            request = Request(BROKER + "/api" + path, data=data, method=method, headers={
                "Authorization": "Basic " + auth, "Content-Type": "application/json",
            })
            with urlopen(request, timeout=10) as response:
                return json.load(response)

        dead = "/queues/%2F/lotecerto.picking.dead"
        count_before = management(dead).get("messages_ready", 0)
        self.assertTrue(management("/exchanges/%2F/amq.default/publish", "POST", {
            "properties": {"message_id": str(uuid4()), "type": "lotecerto.reservation.created.v1"},
            "routing_key": "lotecerto.picking.v1",
            "payload": "{evento invalido",
            "payload_encoding": "string",
        })["routed"])
        eventually(lambda: management(dead).get("messages_ready", 0) > count_before, timeout=45)

    def create_lot(self):
        data = {
            "sku": "E2E-6060", "batch": "LT-" + uuid4().hex[:8], "product": "Basalto 60 × 60",
            "tone": "T01", "caliber": "C01", "location": "D-02-01", "boxes": 10,
        }
        status, lot = call("/api/lots", "POST", data)
        self.assertEqual(201, status, lot)
        self.assertEqual(409, call("/api/lots", "POST", data)[0])
        self.assertEqual(lot, call(f"/api/lots/{lot['id']}")[1])
        return lot

    def test_08_receipt_and_cancellation_preserve_stock_and_history(self):
        lot = self.create_lot()
        lot_path = f"/api/lots/{lot['id']}"
        receipt = {"reference": "NF-E2E", "boxes": 5}
        receipt_key = str(uuid4())
        self.assertEqual(201, call(lot_path + "/receipts", "POST", receipt, receipt_key)[0])
        self.assertEqual(200, call(lot_path + "/receipts", "POST", receipt, receipt_key)[0])
        self.assertEqual(409, call(lot_path + "/receipts", "POST", {**receipt, "boxes": 6}, receipt_key)[0])
        key = str(uuid4())
        self.assertEqual(201, self.reserve(lot, 3, key)[0])
        self.assertEqual(12, call(lot_path)[1]["availableBoxes"])
        eventually(lambda: self.state(key, "ready"))
        barrier = threading.Barrier(2)

        def cancel():
            barrier.wait(timeout=10)
            return call(f"/api/reservations/{key}/cancel", "POST")[0]

        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            results = list(pool.map(lambda _: cancel(), range(2)))
        self.assertEqual([204, 204], results)
        self.assertEqual(409, call(f"/api/reservations/{key}/collect", "POST")[0])
        self.assertTrue(self.state(key, "cancelled"))
        self.assertEqual(15, call(lot_path)[1]["availableBoxes"])
        status, history = call(lot_path + "/history")
        self.assertEqual(200, status, history)
        self.assertEqual(10, history["openingBoxes"])
        self.assertEqual([("cancelled", 3), ("reserved", -3), ("receipt", 5)],
                         [(step["kind"], step["boxes"]) for step in history["movements"]])

    def test_09_collection_and_cancellation_cannot_both_win(self):
        lot = self.create_lot()
        key = str(uuid4())
        self.assertEqual(201, self.reserve(lot, 4, key)[0])
        eventually(lambda: self.state(key, "ready"))
        barrier = threading.Barrier(2)

        def change(action):
            barrier.wait(timeout=10)
            return call(f"/api/reservations/{key}/{action}", "POST")[0]

        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            collect, cancel = pool.map(change, ("collect", "cancel"))
        self.assertEqual([204, 409], sorted([collect, cancel]))
        self.assertTrue(self.state(key, "collected" if collect == 204 else "cancelled"))
        self.assertEqual(6 if collect == 204 else 10, call(f"/api/lots/{lot['id']}")[1]["availableBoxes"])
