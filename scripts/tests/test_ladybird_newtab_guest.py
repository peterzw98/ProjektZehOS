"""Einordnung und Testseite der #1039-Probe (test-ladybird-newtab-guest.py) ohne Gast."""
import http.client
import importlib.util
import json
from pathlib import Path
import socket
import struct
import tempfile
import time
import types
import unittest
from contextlib import redirect_stdout
from io import StringIO


SCRIPT = Path(__file__).resolve().parents[1] / "test-ladybird-newtab-guest.py"


def load():
    spec = importlib.util.spec_from_file_location("ladybird_newtab_guest", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class NewTabProbeTests(unittest.TestCase):
    def setUp(self):
        self.probe = load()

    def test_einordnung_der_befundarten(self):
        classify = self.probe.classify
        entered = 100.0
        self.assertEqual("ok", classify({"gets": 1, "antwort": "vollstaendig", "geladen": 105.0}, 20, entered))
        # Spaete load-Meldung nach der Frist zaehlt nicht als ok; die Antwort war vollstaendig: Art c.
        self.assertEqual("c", classify({"gets": 1, "antwort": "vollstaendig", "geladen": 121.0}, 20, entered))
        self.assertEqual("b", classify({"gets": 0}, 20, entered))
        self.assertEqual("a", classify({"gets": 1, "antwort": "abgebrochen"}, 20, entered))
        # GET angekommen, Antwort noch nicht fertig geschrieben (kein Abbruch gemeldet): weder "a" noch "c".
        self.assertEqual("offen", classify({"gets": 1}, 20, entered))

    def test_mitschrift_behaelt_ersten_wert_und_zaehlt_gets(self):
        log = self.probe.Log()
        log.update(7, gets=1, get=1.0)
        log.update(7, gets=1, get=2.0)
        log.update(7, antwort="vollstaendig")
        log.update(7, antwort="abgebrochen")
        self.assertEqual({"gets": 2, "get": 1.0, "antwort": "vollstaendig"}, log.get(7))
        self.assertEqual({"gets": 0}, log.get(8))

    def test_seite_hat_groesse_titel_und_load_meldung(self):
        body = self.probe.page(12, 64).decode()
        self.assertGreaterEqual(len(body), 64 * 1024)
        self.assertLess(len(body), 66 * 1024)
        self.assertIn("<title>Probe 12</title>", body)
        self.assertIn("fetch('/r/12?", body)

    def test_verzoegerung_fest_oder_reihum(self):
        fixed = types.SimpleNamespace(sweep=False, tab_delay=1.5)
        self.assertEqual(1.5, self.probe.tab_delay(fixed, 3))
        sweep = types.SimpleNamespace(sweep=True, tab_delay=1.5)
        delays = [round(self.probe.tab_delay(sweep, n), 2) for n in range(1, 12)]
        self.assertEqual([0.1, 0.3, 0.5, 0.7, 0.9, 1.1, 1.3, 1.5, 1.7, 1.9, 0.1], delays)

    def test_summe_zaehlt_aufwaermversuche_getrennt(self):
        results = [{"versuche": [{"nr": 1, "ergebnis": "c"}, {"nr": 2, "ergebnis": "ok"}, {"nr": 3, "ergebnis": "b"}]},
                   {"versuche": [{"nr": 1, "ergebnis": "c"}, {"nr": 3, "ergebnis": "ok"}]}]
        counts, warm = self.probe.summarize(results, 2)
        self.assertEqual({"b": 1, "ok": 1}, counts)
        self.assertEqual({"c": 2, "ok": 1}, warm)
        counts, warm = self.probe.summarize(results, 0)
        self.assertEqual({"c": 2, "ok": 2, "b": 1}, counts)
        self.assertEqual({}, warm)

    def history(self, page, reason, url, loading):
        return (f"[History] UI session history page={page} pid=9 reason={reason} url='{url}' uncommitted_navigation=true "
                f"loading_url={loading} pending_traversal_target=None")

    def test_ladephasen_aus_history_zeilen(self):
        start = "file:///usr/lib/ladybird/share/Lagom/ladybird/zehos-start.html"
        lines = [
            # Versuch 1: Startseite begonnen, nicht uebernommen, dann Adresse, Navigation zur Adresse beginnt.
            self.history(2, "load", "about:blank", start),
            self.history(2, "did-start-navigation", "about:blank", start),
            self.history(2, "load", "about:blank", "http://10.0.2.2:1/g/1"),
            self.history(2, "did-start-navigation", "about:blank", "http://10.0.2.2:1/g/1"),
            # Versuch 2: Adresse, bevor WebContent die Startseite begann; keine Navigation zur Adresse.
            self.history(3, "load", "about:blank", start),
            self.history(3, "load", "about:blank", "http://10.0.2.2:1/g/2"),
            # Versuch 3: Startseite schon uebernommen; danach faellt der Tab auf die Startseite zurueck.
            self.history(4, "load", start, "http://10.0.2.2:1/g/3"),
            self.history(4, "display-page-changed", start, "None"),
        ]
        phases = self.probe.history_phases(lines)
        self.assertEqual({"phase": "rennen", "begonnen": True, "rueckfall": False}, phases[1])
        self.assertEqual({"phase": "vor_start", "begonnen": False, "rueckfall": False}, phases[2])
        self.assertEqual("nach_uebernahme", phases[3]["phase"])
        self.assertTrue(phases[3]["rueckfall"])

    def test_ladybird_zeilen_aus_stuecken(self):
        first = "LINUXRUN OUT " + b"[History] teil".hex().upper()
        second = "LINUXRUN OUT " + b" eins\nzwei\n".hex().upper()
        content = f"{first}\n[LAPIC] tick\n{second}\n"
        self.assertEqual(["[History] teil eins", "zwei"], self.probe.ladybird_lines(content))

    def test_auswertung_eines_laufs(self):
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary)
            (work / "vm0").mkdir()
            result = {"vm": 0, "versuche": [{"nr": 1, "ergebnis": "c"}, {"nr": 3, "ergebnis": "b"}], "fehler": None}
            (work / "vm0" / "ergebnis.json").write_text(json.dumps(result), encoding="utf-8")
            line = self.history(5, "load", "about:blank", "http://10.0.2.2:1/g/3") + "\n"
            (work / "vm0" / "serial.log").write_text("LINUXRUN OUT " + line.encode().hex().upper() + "\n", encoding="utf-8")
            summary = self.probe.evaluate(work, 2)
        self.assertEqual({"b": 1}, summary["zaehler"])
        self.assertEqual({"c": 1}, summary["zaehler_aufwaermen"])
        self.assertEqual({"c": {"unbekannt": 1}, "b": {"vor_start/nicht_begonnen": 1}}, summary["phasen_je_ergebnis"])

    def wait_for(self, log, number, key):
        deadline = time.monotonic() + 10
        while key not in log.get(number) and time.monotonic() < deadline:
            time.sleep(0.02)
        return log.get(number)

    def test_server_meldet_vollstaendige_antwort_und_load(self):
        log = self.probe.Log()
        server = self.probe.serve(log, 64)
        try:
            connection = http.client.HTTPConnection("127.0.0.1", server.server_address[1], timeout=10)
            connection.request("GET", "/g/4")
            self.assertGreaterEqual(len(connection.getresponse().read()), 64 * 1024)
            connection.request("GET", "/r/4?0.5")
            connection.getresponse().read()
            connection.close()
            entry = self.wait_for(log, 4, "geladen")
        finally:
            server.shutdown()
            server.server_close()
        self.assertEqual(1, entry["gets"])
        self.assertEqual("vollstaendig", entry["antwort"])
        self.assertIn("geladen", entry)

    def test_server_meldet_abbruch_des_clients_als_art_a(self):
        # Kernbehauptung von Art a: schliesst der Client mitten in der Antwort, scheitert das Schreiben am Server.
        log = self.probe.Log()
        server = self.probe.serve(log, 32 * 1024)
        try:
            client = socket.create_connection(("127.0.0.1", server.server_address[1]), timeout=10)
            client.sendall(b"GET /g/5 HTTP/1.1\r\nHost: x\r\n\r\n")
            self.assertTrue(client.recv(4096).startswith(b"HTTP/1."))
            # Mit SO_LINGER 0 sendet close() ein RST statt FIN; die Seite (32 MiB) passt in keinen Socketpuffer.
            client.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("ii", 1, 0))
            client.close()
            entry = self.wait_for(log, 5, "antwort")
        finally:
            server.shutdown()
            server.server_close()
        self.assertEqual(1, entry["gets"])
        self.assertEqual("abgebrochen", entry["antwort"])
        self.assertEqual("a", self.probe.classify(entry, 20, entry["get"]))

    def test_decode_gibt_ladybird_ausgabe_mit_position_aus(self):
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary)
            (work / "vm0").mkdir()
            line = "LINUXRUN OUT " + b"[History] reason=load\n".hex().upper()
            (work / "vm0" / "serial.log").write_text("[LAPIC] tick\n" + line + "\nLINUXRUN OUT ABC\n", encoding="utf-8")
            output = StringIO()
            with redirect_stdout(output):
                self.assertEqual(0, self.probe.decode(work))
        text = output.getvalue()
        self.assertIn("13: [History] reason=load", text)
        # Ungerade Hexlaenge (zerteilte Zeile) wird verworfen statt ValueError.
        self.assertNotIn("ABC", text)


if __name__ == "__main__":
    unittest.main()
