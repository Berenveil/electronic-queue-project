"""Integration tests against a local app instance and an isolated SQLite database."""

import json
import socket
import sqlite3
import subprocess
import tempfile
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


ROOT = Path(__file__).resolve().parents[1]
DEMO = "2026-01-05"


class ClinicTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        cls.db = Path(temp.name) / "clinic.db"
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            cls.base = f"http://127.0.0.1:{sock.getsockname()[1]}"
        log = open(Path(temp.name) / "app.log", "w+")
        cls.addClassCleanup(log.close)
        app = subprocess.Popen(
            ["dotnet", "run", "--project", "src/App", "--no-launch-profile", "--no-build",
             "--", "--urls", cls.base, "--ConnectionStrings:DefaultConnection", f"Data Source={cls.db}",
             "--Logging:LogLevel:Microsoft", "Warning"],
            cwd=ROOT, stdout=log, stderr=subprocess.STDOUT,
        )

        def stop():
            app.terminate()
            app.wait(timeout=10)
        cls.addClassCleanup(stop)
        for _ in range(150):
            try:
                with urlopen(cls.base + "/api/health", timeout=1) as response:
                    if response.status == 200:
                        return
            except URLError:
                if app.poll() is not None:
                    break
                time.sleep(0.1)
        log.seek(0)
        raise RuntimeError("Application did not start. Run dotnet build first.\n" + log.read())

    def request(self, path, method="GET", body=None, expected=200):
        raw = json.dumps(body).encode() if body is not None else None
        req = Request(self.base + "/api/" + path, data=raw, method=method,
                      headers={"Content-Type": "application/json"})
        try:
            response = urlopen(req, timeout=10)
        except HTTPError as error:
            response = error
        with response:
            data = response.read()
            self.assertEqual(response.status, expected, data.decode())
            return json.loads(data) if data else None

    def book(self, doctor, service, start, date=DEMO, expected=201):
        return self.request("tickets", "POST", {
            "phone": "+70000000000", "lastName": "Тест", "firstName": "Пациент",
            "employeeId": doctor, "serviceId": service, "scheduledAt": f"{date}T{start}:00",
        }, expected)

    def test_move_block_and_preserve_booked_time(self):
        day = "doctors/5/availability?date=" + DEMO
        original = self.request(day)
        ticket = self.book(5, 6, "09:00")

        def edit(action, start, end, new_start=None, expected=204, revision=None):
            return self.request(day, "POST", {
                "action": action, "start": start, "end": end, "newStart": new_start,
                "revision": self.request(day)["revision"] if revision is None else revision,
            }, expected)

        edit("block", "09:20:00", "10:00:00", expected=409)
        edit("move", "08:00:00", "08:30:00", "08:45:00", expected=409)
        self.book(5, 6, "08:45", expected=409)
        self.assertEqual(original["revision"], self.request(day)["revision"])
        edit("block", "09:30:00", "10:10:00")
        edit("move", "08:00:00", "08:30:00", "15:10:00")
        edit("move", "08:30:00", "09:00:00", "15:10:00", expected=409)
        edit("add", "11:00:00", "12:00:00", expected=409)
        edit("add", "16:00:00", "17:00:00", expected=409, revision=original["revision"])
        self.assertEqual(self.request("tickets/" + ticket["ticketNumber"])["scheduledAt"], ticket["scheduledAt"])

        slots = self.request("doctors/5/slots?serviceId=6&date=" + DEMO)
        times = {s["start"][11:16] for s in slots}
        self.assertTrue({"08:30", "10:10", "15:10"}.issubset(times))
        self.assertFalse({"08:00", "09:00", "09:30", "10:00"} & times)
        self.book(5, 6, "08:00", expected=409)
        self.book(5, 6, "09:45", expected=409)
        self.book(5, 6, "15:10")
        self.request("tickets/" + ticket["ticketNumber"] + "/cancel", "POST")
        replacement = self.book(5, 6, "09:00")
        self.assertNotEqual(ticket["ticketNumber"], replacement["ticketNumber"])

        edit("add", "09:30:00", "10:10:00")
        self.book(5, 7, "09:30")  # A 60-minute visit spans the reopened break.

    def test_doctor_sees_nurse_edits_on_a_day_without_tickets(self):
        day = "doctors/14/availability?date=" + DEMO
        def edit(action, start, end, new_start=None):
            revision = self.request(day)["revision"]
            self.request(day, "POST", {"revision": revision, "action": action,
                         "start": start, "end": end, "newStart": new_start}, 204)
            return self.request(day)

        blocked = edit("block", "12:50:00", "13:00:00")
        self.assertIn("закрыт интервал 12:50–13:00", blocked["lastChange"])
        self.assertEqual([(i["start"], i["end"]) for i in blocked["intervals"]],
                         [("08:00:00", "12:50:00"), ("13:00:00", "15:00:00")])
        moved = edit("move", "08:00:00", "08:30:00", "15:30:00")
        self.assertIn("08:00–08:30 перенесён на 15:30–16:00", moved["lastChange"])
        self.assertEqual(self.request("doctors/14/schedule?date=" + DEMO), [])
        self.assertIsNone(self.request("doctors/14/availability?date=2026-01-06")["lastChange"])

    def test_reception_queue_and_date_isolation(self):
        doctor = "doctors/1/"
        reception = doctor + "reception?date=" + DEMO
        queue = doctor + "queue?date=" + DEMO
        call = doctor + "call-next?date=" + DEMO
        self.assertEqual(self.request(queue)["waitingCount"], 0)
        first = self.book(1, 1, "08:00")
        second = self.book(1, 1, "09:00")
        self.assertIsNone(self.request(queue)["averageWaitMinutes"])
        self.request(doctor + "call-next?date=2026-01-06", "POST", expected=404)

        for status, busy in [("in_progress", True), ("paused", False), ("finished", False), ("waiting", False)]:
            self.request(reception, "PUT", {"status": status}, 204)
            room = self.request(queue)["room"]
            board = self.request("rooms?date=" + DEMO)
            self.assertEqual(next(r for r in board if r["employeeId"] == 1), room)
            self.assertEqual((room["status"], room["isBusy"]), (status, busy))
            if status in ("paused", "finished"):
                self.request(call, "POST", expected=409)
        self.request(reception, "PUT", {"status": "invalid"}, 400)
        self.assertEqual(self.request(call, "POST")["ticketNumber"], first["ticketNumber"])
        self.assertEqual(self.request(queue)["waitingCount"], 1)
        visit = "tickets/" + first["ticketNumber"]
        self.request(visit + "/start", "POST")
        self.assertTrue(self.request(queue)["room"]["isBusy"])
        self.request(reception, "PUT", {"status": "paused"}, 204)
        self.assertTrue(self.request(queue)["room"]["isBusy"])
        self.request(reception, "PUT", {"status": "finished"}, 409)
        self.request(visit + "/complete", "POST")
        self.assertEqual(self.request(queue)["averageWaitMinutes"], 0)
        self.assertFalse(self.request(queue)["room"]["isBusy"])
        self.request("tickets/" + second["ticketNumber"] + "/cancel", "POST")
        self.assertEqual(self.request(queue)["waitingCount"], 0)

    def test_average_uses_only_recent_completed_visits_with_observed_waits(self):
        self.book(3, 1, "10:00")
        now = datetime.now(timezone.utc).replace(microsecond=0, tzinfo=None)
        with sqlite3.connect(self.db) as db:
            def history(key, doctor, booked, lateness, called, completed, status="completed"):
                # The scheduled visit is in Moscow time. Event timestamps are UTC.
                scheduled = now + timedelta(minutes=booked)
                def stamp(dt):
                    return dt.isoformat(sep=" ")
                db.execute("""
                    INSERT INTO Appointments (TicketNumber, EmployeeId, ClientId, ServiceId, Status,
                        ScheduledAt, CreatedAt, CalledAtUtc, CompletedAtUtc) VALUES (?, ?, 1, 1, ?, ?, ?, ?, ?)
                """, (key, doctor, status, stamp(scheduled + timedelta(hours=3)),
                      stamp(scheduled + timedelta(minutes=lateness)),
                      stamp(scheduled + timedelta(minutes=called)) if called is not None else None,
                      stamp(now + timedelta(minutes=completed)) if completed is not None else None))
            history("sample-a", 3, -300, -60, 10, -240)       # 10 minutes
            history("sample-b", 3, -200, 15, 35, -120)       # 20 minutes from late booking
            history("early", 3, -100, -60, -5, -50)          # Early call counts as zero
            history("legacy", 3, -400, -60, None, -300)
            history("old", 3, -13000, -60, 100, -12000)
            history("unfinished", 3, -500, -60, 100, None, "called")
            history("other", 2, -500, -60, 100, -300)
        summary = self.request("doctors/3/queue?date=" + DEMO)
        self.assertEqual((summary["periodDays"], summary["averageWaitMinutes"]), (7, 10))

    def test_booking_and_closure_cannot_both_claim_the_same_time(self):
        date = "2030-02-11"
        day = "doctors/6/availability?date=" + date
        opening = {"revision": 0, "action": "add", "start": "12:00:00", "end": "13:00:00"}
        self.request(day, "POST", opening, 204)
        block = {**opening, "revision": 1, "action": "block"}
        # Either request can win. The other must return a conflict.
        def try_action(fn):
            try:
                fn()
                return "saved"
            except HTTPError as error:
                with error:
                    self.assertEqual(error.code, 409)
                return "conflict"

        def post(path, body):
            req = Request(self.base + "/api/" + path, data=json.dumps(body).encode(),
                          headers={"Content-Type": "application/json"})
            with urlopen(req, timeout=10):
                pass

        ticket = {"phone": "+70000000006", "lastName": "Тест", "firstName": "Пациент",
                  "employeeId": 6, "serviceId": 6, "scheduledAt": date + "T12:15:00"}
        with ThreadPoolExecutor(2) as pool:
            outcomes = list(pool.map(try_action, [lambda: post(day, block), lambda: post("tickets", ticket)]))
        self.assertCountEqual(outcomes, ["saved", "conflict"])
        current = self.request(day)
        self.assertEqual(bool(current["intervals"]), bool(current["booked"]))


if __name__ == "__main__":
    unittest.main()
