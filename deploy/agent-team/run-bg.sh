#!/usr/bin/env bash
# Startet einen langen Befehl (Gastmatrix, nativer Bau) losgelöst vom Einzellauf und weckt den Agenten danach über
# seine Weckdatei (dispatcher.py, poll_wake). Der Einzellauf endet sofort; so frisst ein Gastlauf kein Zeitlimit,
# und das Ergebnis geht nicht verloren, wenn der Lauf vorher endet.
#   run-bg.sh <wake-datei> <ergebnis-ordner> -- <befehl> [argumente…]
# Ergebnis: <ordner>/out.log (stdout+stderr), <ordner>/exit (Exitcode), <ordner>/dauer (Sekunden), <ordner>/pid.
set -euo pipefail
if [ $# -lt 4 ] || [ "$3" != "--" ]; then
  echo "Aufruf: run-bg.sh <wake-datei> <ergebnis-ordner> -- <befehl> [argumente…]" >&2; exit 1
fi
wake=$1 out=$2; shift 3
mkdir -p "$out"
if [ -e "$out/pid" ] && kill -0 "$(cat "$out/pid")" 2>/dev/null; then
  echo "Im Ordner $out läuft schon ein Job (pid $(cat "$out/pid"))" >&2; exit 2
fi
rm -f "$out/exit" "$out/dauer"
# setsid: eigene Sitzung, überlebt das Ende des Einzellaufs; stdin zu, damit nichts auf Eingabe wartet
setsid bash -c '
  start=$(date +%s)
  "${@:3}" >"$2/out.log" 2>&1 </dev/null; code=$?
  echo $(( $(date +%s) - start )) >"$2/dauer"
  echo $code >"$2/exit"
  # Erst die Ergebnisdateien, dann die Weckdatei: der geweckte Lauf findet alles vor
  printf "Hintergrundjob fertig: exit=%s, Ergebnis %s\n" "$code" "$2" >"$1.tmp" && mv "$1.tmp" "$1"
' run-bg "$wake" "$out" "$@" </dev/null >/dev/null 2>&1 &
echo $! >"$out/pid"
echo "gestartet: pid $(cat "$out/pid"), Ergebnis in $out, weckt über $wake"
