#!/usr/bin/env python3
# Beobachter für einen interaktiven Lead (Monitor-Werkzeug): jede ausgegebene Zeile weckt die Sitzung und kostet einen
# Zug mit dem ganzen Kontext. Deshalb sofort nur, was eine Entscheidung braucht ([BLOCKER], [FRAGE], [FREIGABE?], [UEBERGABE], Nachrichten anderer Leads (agent-laser-dispatch),
# „mergebereit“, Discord-Zeilen, Verbindungsabbruch); alle anderen Nennungen sammelt er und gibt sie gebündelt alle
# --interval Sekunden aus, Teilzeilen „(i/n)“ zu einer Nachricht zusammengefügt.
#   lead-watch.py --log <channel.log|log.txt> --nick <lead-nick> [--interval 900]
import argparse, os, re, sys, time

# Unter Windows ist stdout an einer Pipe nicht UTF-8; ein Emoji in einer Discord-Zeile beendete den Beobachter sonst still
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
try:
    from dispatcher import addressed, mention_pattern  # dieselbe Adressregel wie beim Wecken der Agenten
except ImportError:
    # dispatcher.py braucht fcntl (nur Linux); Leads laufen auch unter Windows. Gleiche Regel, test_lead_watch.py
    # vergleicht beide unter Linux.
    def mention_pattern(nick):
        return re.compile(rf"(?<![A-Za-z0-9_\-]){re.escape(nick)}(?![A-Za-z0-9_\-])", re.IGNORECASE)

    def addressed(text, target, nick, pattern):
        if target.lower() == nick.lower():
            return True
        if re.search(rf"{pattern.pattern}\s*:", text, re.IGNORECASE):
            return True
        head, sep, _ = text[:160].partition(": ")
        return bool(pattern.search(head if sep else text))

LINE = re.compile(r"^\S+ (\S+) << :([^!\s]+)!\S* PRIVMSG (\S+) :(.*)$")
URGENT = re.compile(r"\[(BLOCKER|FRAGE|FREIGABE\?|UEBERGABE)\]|mergebereit", re.IGNORECASE)
# Andere Leads (kein Untergebener): ihre Nachrichten an uns brauchen eine Antwort, also nie gesammelt
PEER_LEADS = {"agent-laser-dispatch"}
PART = re.compile(r"\s*\((\d+)/(\d+)\)\s*$")
MAX_OUT = 400


def classify(raw, nick, pattern):
    """('sofort'|'sammeln', zeit, absender, kanal, text) oder None, wenn die Zeile den Lead nichts angeht."""
    m = LINE.match(raw)
    if not m:
        # Nur Relay-Zeilen ohne PRIVMSG-Form; derselbe Wortlaut im Chattext weckt nicht
        if re.match(r"^(\S+ \S+ )?-- (Verbindung|abgemeldet)", raw):
            return ("sofort", "", "relay", "", raw.strip())
        return None
    ts, sender, target, text = m.groups()
    if sender.lower() == nick.lower():
        return None
    if sender.lower() == "discord" and target.lower() in ("#general", "#first", "#second", "#third"):
        return ("sofort", ts, sender, target, text)
    if not addressed(text, target, nick, pattern):
        return None
    return ("sofort" if URGENT.search(text) or sender.lower() in PEER_LEADS else "sammeln", ts, sender, target, text)


def digest(items):
    """Fügt aufeinanderfolgende Teilzeilen desselben Absenders zusammen; je Nachricht eine Ausgabezeile."""
    out, cur = [], None
    for _, ts, sender, target, text in items:
        m = PART.search(text)
        body = PART.sub("", text)
        if cur and cur["sender"] == sender and cur["open"]:
            cur["text"] += " " + body.split(": ", 1)[-1] if body.startswith(cur["prefix"]) else " " + body
        else:
            cur = {"ts": ts, "sender": sender, "target": target, "text": body,
                   "prefix": body.split(": ", 1)[0] + ": " if ": " in body[:120] else ""}
            out.append(cur)
        cur["open"] = bool(m) and m.group(1) != m.group(2)
    return [f"{c['ts']} {c['sender']} {c['target']}: {c['text']}"[:MAX_OUT] for c in out]


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--log", required=True)
    p.add_argument("--nick", required=True)
    p.add_argument("--interval", type=float, default=900)
    a = p.parse_args(argv)
    pattern = mention_pattern(a.nick)
    pos = os.path.getsize(a.log) if os.path.exists(a.log) else 0
    buf, rest, last = [], b"", time.time()
    while True:
        try:
            size = os.path.getsize(a.log)
        except FileNotFoundError:
            size = 0
        if size < pos:
            pos, rest = 0, b""            # Protokoll neu begonnen; eine alte Teilzeile gehört nicht davor
        if size > pos:
            with open(a.log, "rb") as f:
                f.seek(pos); data = rest + f.read(size - pos)
            pos = size
            *lines, rest = data.split(b"\n")
            for raw in lines:
                hit = classify(raw.decode(errors="replace"), a.nick, pattern)
                if not hit:
                    continue
                if hit[0] == "sofort":
                    for l in digest(buf) + digest([hit]):
                        print(l, flush=True)
                    buf, last = [], time.time()
                else:
                    buf.append(hit)
        if buf and time.time() - last >= a.interval:
            print(f"[Sammlung {len(buf)} Zeilen]", flush=True)
            for l in digest(buf):
                print(l, flush=True)
            buf, last = [], time.time()
        time.sleep(5)


if __name__ == "__main__":
    main()
