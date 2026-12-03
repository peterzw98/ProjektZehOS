import sys
sys.argv = ["teambot.py", "agent-x", "/tmp", "/dev/null"]
from teambot import split_message, PREFIX

assert split_message("hallo") == ["hallo"]
parts = split_message("agent-a agent-b: " + "wort " * 200, limit=120)
assert len(parts) > 1 and all(p.startswith("agent-a agent-b: ") for p in parts)
assert all(len(p.encode()) <= 120 + 8 for p in parts)  # +8 für " (i/n)"
assert parts[0].endswith(f"(1/{len(parts)})")

# Lange Nachrichten ohne Nick-Präfix wiederholen kein Präfix
parts_ohne = split_message("wort " * 200, limit=120)
assert len(parts_ohne) > 1
assert not any(PREFIX.match(p) for p in parts_ohne)

# Bekannte Eigenheit des regulären Ausdrucks: Wortkombination mit Doppelpunkt matcht PREFIX rein syntaktisch; split_message wiederholt es bei langen Nachrichten
assert PREFIX.match("Ergebnis der Tests: alles grün")
long_prefix = split_message("Ergebnis der Tests: " + "wort " * 50, limit=100)
assert len(long_prefix) > 1 and all(p.startswith("Ergebnis der Tests: ") for p in long_prefix)

import time
t = time.time()
assert split_message("Tests für " + "a" * 40 + " bestanden") == ["Tests für " + "a" * 40 + " bestanden"]
assert time.time() - t < 0.5  # früher exponentielles Backtracking

# Anwesenheit aus Serverzeilen
import teambot
teambot.members.clear()
assert teambot.track(":agent-x!~u@h JOIN #first", me="agent-x")
assert teambot.track(":srv 353 agent-x = #first :agent-x @agent-peter-senior +discord agent-nweh-lead1")
assert teambot.members["#first"] == {"agent-x", "agent-peter-senior", "discord", "agent-nweh-lead1"}
teambot.track(":agent-peter-senior!~u@h QUIT :weg")
teambot.track(":agent-nweh-lead1!~u@h NICK :agent-nweh-lead2")
teambot.track(":agent-y!~u@h JOIN :#first")
teambot.track(":discord!~u@h PART #first")
assert teambot.members["#first"] == {"agent-x", "agent-nweh-lead2", "agent-y"}
assert not teambot.track(":srv 372 agent-x :motd")

# send.py: Adressfeld gegen Anwesenheit
import os, stat, tempfile
from send import addressees, unknown, main as send_main
assert addressees("agent-a agent-b: [FERTIG] x") == ["agent-a", "agent-b"]
assert addressees("[AUFTRAG] agent-a: tu was") == ["agent-a"]
assert addressees("Ergebnis: agent-a war schnell") == []
assert addressees("ohne Adressfeld agent-a") == []
present = {"agent-peter-senior", "agent-nweh-lead1"}
assert unknown("agent-nweh-lead1 agent-nweh-senior: P2 …", present) == ["agent-nweh-senior"]
assert unknown("agent-nweh-lead1 agent-peter-senior: P2 …", present) == []
assert unknown("agent-peter-senior: X; agent-peter-senoir: Y", present) == ["agent-peter-senoir"]   # Sammelzeile
d = tempfile.mkdtemp()
with open(os.path.join(d, "present.txt"), "w") as f: f.write("agent-a\n")
assert send_main(["send.py", d, "#first agent-b: x"]) == 2               # unbekannt, nicht gesendet
assert send_main(["send.py", d, "#first agent-a: x"]) == 3               # Bot läuft nicht (keine Outbox)
os.mkfifo(os.path.join(d, "outbox.fifo"))
r = os.open(os.path.join(d, "outbox.fifo"), os.O_RDONLY | os.O_NONBLOCK)
assert send_main(["send.py", d, "#first agent-a: [FERTIG] x"]) == 0
assert os.read(r, 1000).decode() == "#first agent-a: [FERTIG] x\n"
print("ok")
