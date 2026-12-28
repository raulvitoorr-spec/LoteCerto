"""Load and disaster-recovery checks against an isolated, unauthenticated Compose stack."""
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import time
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from ops.database import backup, docker, literal, requeue, restore, snapshot, sql

BASE = os.getenv("BASE_URL", "http://127.0.0.1:8080")
WRITERS = 32
STOCK = 16


def call(route, method="GET", data=None, key=None):
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Idempotency-Key"] = key
    body = json.dumps(data).encode() if data is not None else None
    request = Request(BASE + "/api" + route, method=method, data=body, headers=headers)
    try:
        response = urlopen(request, timeout=12)
    except HTTPError as error:
        response = error
    with response:
        return response.status, json.load(response)


class Operations(unittest.TestCase):
    def test_01_parallel_writers_preserve_stock_and_drain_outbox(self):
        status, lot = call("/lots", "POST", {
            "sku": "LOAD-9090", "product": "Revestimento de teste", "batch": "LOAD-" + uuid4().hex[:10],
            "tone": "T01", "caliber": "C01", "location": "CARGA", "boxes": STOCK,
        })
        self.assertEqual(201, status, lot)

        def reserve(index):
            key = str(uuid4())
            begin = time.perf_counter()
            status, payload = call("/reservations", "POST", {
                "lotId": lot["id"], "orderNumber": "LOAD-" + str(index), "boxes": 1,
            }, key)
            return key, status, time.perf_counter() - begin, payload

        start = time.perf_counter()
        with ThreadPoolExecutor(max_workers=16) as pool:
            results = list(pool.map(reserve, range(WRITERS)))
        elapsed = time.perf_counter() - start
        accepted = {key for key, code, _, _ in results if code == 201}
        conflicts = [payload for _, code, _, payload in results if code == 409]
        self.assertEqual(STOCK, len(accepted), results)
        self.assertEqual(WRITERS - STOCK, len(conflicts), results)
        self.assertTrue(all("suficientes" in problem["title"] for problem in conflicts))
        self.assertEqual(0, call(f"/lots/{lot['id']}")[1]["availableBoxes"])

        deadline = time.monotonic() + 60
        while time.monotonic() < deadline:
            _, reservations = call("/reservations?status=ready")
            pending = call("/summary")[1]["pending"]
            if not pending and accepted <= {reservation["id"] for reservation in reservations}:
                break
            time.sleep(0.5)
        else:
            self.fail("As reservas aceitas não chegaram à expedição.")

        times = sorted(duration for _, _, duration, _ in results)
        report = {"attempts": WRITERS, "clients": 16, "accepted": len(accepted),
                  "stockConflicts": len(conflicts), "endingStock": 0,
                  "p95Ms": round(times[math.ceil(0.95 * len(times)) - 1] * 1000, 2),
                  "elapsedSeconds": round(elapsed, 3)}
        self.assertLess(report["p95Ms"], 5000, report)
        print(json.dumps({"load": report}), flush=True)
        if output := os.getenv("LOAD_REPORT"):
            Path(output).write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    def test_02_sql_backup_restore_matches_source(self):
        baseline = snapshot()
        with TemporaryDirectory() as directory:
            artifact = Path(directory) / "lotecerto.bak"
            backup("LoteCerto", artifact)
            self.assertGreater(artifact.stat().st_size, 0)
            recovered = restore(artifact, keep=False)
            self.assertEqual(baseline, recovered["snapshot"])
            self.assertFalse(recovered["kept"])
            self.assertEqual(baseline, snapshot())
            print(json.dumps({"restoreVerified": recovered["snapshot"]}), flush=True)

    def test_03_outbox_replay_recovers_a_reservation_with_no_picking_task(self):
        lot_status, lot = call("/lots", "POST", {
            "sku": "REC-9090", "product": "Lote para recuperação", "batch": "REC-" + uuid4().hex[:10],
            "tone": "T01", "caliber": "C01", "location": "REC", "boxes": 3,
        })
        self.assertEqual(201, lot_status, lot)
        key = str(uuid4())
        try:
            docker("stop", "worker")
            self.assertEqual(201, call("/reservations", "POST", {
                "lotId": lot["id"], "orderNumber": "REPLAY-E2E", "boxes": 1,
            }, key)[0])
            sql(f"UPDATE dbo.Outbox SET PublishedAt = SYSUTCDATETIME() WHERE Id = {literal(key)};", "LoteCerto")
            self.assertEqual(1, requeue("LoteCerto"))
            self.assertEqual(1, requeue("LoteCerto", apply=True))
            self.assertEqual(0, requeue("LoteCerto", apply=True))
        finally:
            docker("start", "worker")
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline:
            status, order = call(f"/reservations/{key}")
            if status == 200 and order["status"] == "ready":
                break
            time.sleep(0.5)
        else:
            self.fail("A reserva recuperada não chegou à lista da expedição.")

