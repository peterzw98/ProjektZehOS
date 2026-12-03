#!/usr/bin/env bash
# Startet einen langen Befehl (Gastmatrix, nativer Bau) losgelöst vom Einzellauf und weckt den Agenten danach über
# seine Weckdatei (dispatcher.py, poll_wake). Der Einzellauf endet sofort; so frisst ein Gastlauf kein Zeitlimit,
# und das Ergebnis geht nicht verloren, wenn der Lauf vorher endet.
#   run-bg.sh <wake-datei> <ergebnis-ordner> -- <befehl> [argumente…]
# Ergebnis: <ordner>/out.log (stdout+stderr), <ordner>/exit (Exitcode), <ordner>/dauer (Sekunden), <ordner>/pid.
# Der Job belegt solange einen Platz in den Sperrdateien des Dispatchers (RUNBG_SLOTS_DIR, Standard wie
# start-agent.sh), damit die Grenze gleichzeitiger Bau- und Gastläufe ihn mitzählt; ist keiner frei, wartet er.
set -euo pipefail
if [ $# -lt 4 ] || [ "$3" != "--" ]; then
  echo "Aufruf: run-bg.sh <wake-datei> <ergebnis-ordner> -- <befehl> [argumente…]" >&2; exit 1
fi
wake=$1 out=$2; shift 3
slots=${RUNBG_SLOTS_DIR:-$HOME/zehos-team/.dispatch-slots}
max=${RUNBG_MAX_PARALLEL:-${DISPATCH_PARALLEL:-2}}
mkdir -p "$out" "$slots"
# Nur ein noch laufender run-bg-Job blockiert, nicht eine alte pid-Datei mit wiederverwendeter PID
if [ -e "$out/pid" ] && ps -o args= -p "$(cat "$out/pid")" 2>/dev/null | grep -q run-bg; then
  echo "Im Ordner $out läuft schon ein Job (pid $(cat "$out/pid"))" >&2; exit 2
fi
rm -f "$out/exit" "$out/dauer"
# setsid: eigene Sitzung, überlebt das Ende des Einzellaufs; stdin zu, damit nichts auf Eingabe wartet
setsid bash -c '
  wake=$1 out=$2 slots=$3 max=$4; shift 4
  while :; do
    for i in $(seq 0 $((max - 1))); do
      exec 9>>"$slots/slot$i"
      if flock -n 9; then break 2; fi
      exec 9>&-
    done
    sleep 10
  done
  start=$(date +%s)
  "$@" >"$out/out.log" 2>&1 </dev/null 9>&-; code=$?
  echo $(( $(date +%s) - start )) >"$out/dauer"
  echo $code >"$out/exit"
  # Erst die Ergebnisse, dann wecken; anhängen, damit eine schon liegende Weckzeile des Agenten erhalten bleibt
  printf "Hintergrundjob fertig: exit=%s, Ergebnis %s\n" "$code" "$out" >>"$wake"
' run-bg "$wake" "$out" "$slots" "$max" "$@" </dev/null >/dev/null 2>&1 &
echo $! >"$out/pid"
echo "gestartet: pid $(cat "$out/pid"), Ergebnis in $out, weckt über $wake (wartet, bis ein Platz in $slots frei ist)"
