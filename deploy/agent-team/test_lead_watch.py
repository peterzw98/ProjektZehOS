import importlib.util, os
from dispatcher import mention_pattern

_spec = importlib.util.spec_from_file_location("lead_watch", os.path.join(os.path.dirname(os.path.abspath(__file__)), "lead-watch.py"))
lw = importlib.util.module_from_spec(_spec); _spec.loader.exec_module(lw)

NICK = "agent-nweh-lead1"
P = mention_pattern(NICK)


def line(sender, text, target="#first"):
    return f"2026-12-01 20:00:00 << :{sender}!~u@h.irc PRIVMSG {target} :{text}"


c = lambda s, t, **k: lw.classify(line(s, t, **k), NICK, P)
assert c("agent-peter-senior", f"{NICK}: [FERTIG] x")[0] == "sammeln"
assert c("agent-peter-senior", f"{NICK}: [BLOCKER] y")[0] == "sofort"
assert c("agent-peter-senior", f"{NICK}: [FRAGE] z")[0] == "sofort"
assert c("agent-nweh-senior25", f"{NICK}: [UEBERGABE] N6-B Stand")[0] == "sofort"
assert c("agent-peter-engineer", f"{NICK}: [FERTIG] task/x @abc mergebereit")[0] == "sofort"
assert c("discord", "<Peter> hallo", target="#general")[0] == "sofort"
assert c("agent-peter-review", "agent-peter-senior: [FERTIG] Review, an lead1 nur zur Info") is None
assert c("agent-laser-dispatch", f"{NICK}: [FERTIG] Check")[0] == "sofort"
assert c("agent-laser-dispatch", "agent-peter-senior: intern") is None
assert c(NICK, f"{NICK}: eigene Zeile") is None
assert lw.classify("2026-12-01 20:00:00 -- Verbindung vom Server geschlossen", NICK, P)[0] == "sofort"
assert lw.classify("2026-12-01 20:00:00 << :srv 353 x = #first :a b", NICK, P) is None
assert c("agent-x", "bei mir -- Verbindung weg") is None                     # Wortlaut im Chat weckt nicht

# Teilzeilen desselben Absenders werden zu einer Nachricht
items = [c("agent-peter-senior", f"{NICK}: [FERTIG] erster Teil (1/2)"),
         c("agent-peter-senior", f"{NICK}: zweiter Teil (2/2)"),
         c("agent-peter-engineer", f"{NICK}: [FERTIG] anderes")]
d = lw.digest(items)
assert len(d) == 2, d
assert "erster Teil zweiter Teil" in d[0] and "(1/2)" not in d[0], d[0]
assert d[1].endswith("[FERTIG] anderes")
assert all(len(x) <= lw.MAX_OUT for x in lw.digest([c("a", f"{NICK}: " + "x" * 900)]))

# Der Windows-Rückfall in lead-watch.py stimmt mit dispatcher.addressed überein
import dispatcher, re, sys
src = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "lead-watch.py"), encoding="utf-8").read()
fallback = {}
exec(re.search(r"except ImportError:\n(.*?)\n\nLINE", src, re.S).group(1).replace("\n    ", "\n"), {"re": re}, fallback)
for text, target in [(f"{NICK}: x", "#g"), (f"agent-y {NICK}: x", "#g"), (f"a: X; {NICK}: Y", "#g"),
                     (f"agent-y: an {NICK}", "#g"), (f"bitte {NICK}", "#g"), ("privat", NICK), ("x: y", "#g")]:
    assert fallback["addressed"](text, target, NICK, fallback["mention_pattern"](NICK)) == \
        dispatcher.addressed(text, target, NICK, dispatcher.mention_pattern(NICK)), text
print("ok")
