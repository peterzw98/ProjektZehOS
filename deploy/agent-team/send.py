#!/usr/bin/env python3
# Sendet eine Zeile über die Outbox von teambot.py und prüft vorher das Adressfeld: Jeder agent-*-Nick vor dem
# ersten ": " muss in present.txt des Bots stehen. Ein Tippfehler im Nick (agent-nweh-senior statt agent-peter-senior)
# weckte sonst niemanden, und die Meldung ginge still verloren.
#   send.py <irc-dir> '#kanal agent-x: [FERTIG] …'      Exit 0 gesendet, 2 unbekannter Nick, 3 Bot läuft nicht
import errno, os, re, sys

NICK_TOKEN = re.compile(r"^agent-[A-Za-z0-9_\-]+$")
NICK_COLON = re.compile(r"(?<![A-Za-z0-9_\-])(agent-[A-Za-z0-9_\-]+)\s*:")


def addressees(text):
    """agent-*-Nicks, die dispatcher.addressed wecken würde: im Adressfeld (vor dem ersten ": " in den ersten
    160 Zeichen) und als „nick:“ irgendwo (Sammelzeilen „a: X; b: Y“)."""
    head, sep, _ = text[:160].partition(": ")
    found = [t for t in (w.strip(",;") for w in head.split()) if NICK_TOKEN.match(t)] if sep else []
    return found + [n for n in NICK_COLON.findall(text) if n not in found]


def unknown(text, present):
    return [n for n in addressees(text) if n.lower() not in present]


def main(argv):
    if len(argv) < 3:
        print(__doc__ or "send.py <irc-dir> '<zeile>'", file=sys.stderr)
        return 1
    irc, line = argv[1], " ".join(argv[2:]).replace("\n", " ")
    text = line.split(" ", 1)[1] if line.startswith("#") and " " in line else line
    try:
        with open(os.path.join(irc, "present.txt")) as f:
            present = {l.strip().lower() for l in f if l.strip()}
    except FileNotFoundError:
        present = None
        print("Warnung: present.txt fehlt (alter Bot?), Adressfeld ungeprüft", file=sys.stderr)
    bad = unknown(text, present) if present is not None else []
    if bad:
        agents = sorted(n for n in present if n.startswith("agent-"))
        print(f"nicht gesendet: {', '.join(bad)} ist nicht im Kanal. Anwesend: {' '.join(agents)}", file=sys.stderr)
        return 2
    try:
        fd = os.open(os.path.join(irc, "outbox.fifo"), os.O_WRONLY | os.O_NONBLOCK)
    except OSError as e:
        if e.errno in (errno.ENXIO, errno.ENOENT):
            print("nicht gesendet: teambot.py liest die Outbox nicht (Bot läuft nicht)", file=sys.stderr)
            return 3
        raise
    with os.fdopen(fd, "w") as f:
        f.write(line + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
