#!/bin/bash
# lauf.sh <work> <iso> <smp> <clips> [breite] [sek]: Gast, Ladybird maximiert, Clips nacheinander
cd /home/peter/zehos-team/agent-peter-senior/vr; S=../wt-1156t/scripts/test-ladybird-video-guest.py; W=$1
c(){ python3 $S "$1" --work $W "${@:2}"; }
[ -e $W ] && { echo "$W gibt es schon"; exit 1; }; touch mess.log; L0=$(wc -l < mess.log)
ZEHOS_QEMU_SMP=$3 timeout 240 python3 $S start --iso $2 --disk ../lv/${DISK:-prep6}/data.qcow2 --work $W --memory 4096M </dev/null >$W.out 2>&1 || { tail -5 $W.out; exit 1; }
sleep 4; c click 804 128; sleep 3; c url "http://10.0.2.2:18373/r.html?t=$4&w=${5:-1280}&s=${6:-20}"
for ((i=0;i<40;i++)); do sleep 1; tail -n +$((L0+1)) mess.log | grep -q bereit && break; done; [ $i = 40 ] && { echo "Seite nicht bereit"; c shot fehler; c stop; exit 1; }
sleep 2; c click 700 400; P=$(python3 -c "import json;print(json.load(open('$W/vm.json'))['pid'])"); T0=$(awk '{print $14+$15}' /proc/$P/stat); D0=$(date +%s)
n=$(echo $4 | tr , ' ' | wc -w); sleep 15; c shot spielt
for ((i=0;i<n*(${6:-20}+25);i++)); do sleep 1; tail -n +$((L0+1)) mess.log | grep -q fertig && break; done
echo "== $W smp$3 $2 last=$(cut -d' ' -f1 /proc/loadavg) qemu-cpu=$(( ($(awk '{print $14+$15}' /proc/$P/stat)-T0)/($(date +%s)-D0) ))%"
c shot ende; c stop; sleep 2; tail -n +$((L0+1)) mess.log; grep -a VIDEOPROBE $W/serial.log; rm -f $W/data.qcow2
