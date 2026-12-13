#!/usr/bin/env python3
"""#1156: Video in Ladybird im ZehOS-Gast messen (Stufe 0): Codecs, <video>, MSE, Ton, Bildrate, freie Bedienung fuer YouTube.

Unterbefehle (Arbeitsordner --work; der Gast laeuft zwischen den Aufrufen weiter):
  prep   leere Datenplatte, Konto tester, pkg update und pkg install ladybird aus der veroeffentlichten Quelle (Internet) oder --repo.
  serve  Testserver an 127.0.0.1:18080 (im Gast 10.0.2.2) mit Testseite und Clips aus --media; schreibt Meldungen nach --log.
  start  Gast auf einem Overlay der prep-Platte starten, anmelden, DHCP, Ladybird oeffnen. Ton: intel-hda mit WAV-Aufnahme.
  url/key/click/wheel/shot  Bedienung des laufenden Gasts.    stop  Gast beenden.
Die Testseite /v.html?t=<Schritte> arbeitet die Schritte der Reihe nach ab und meldet je Schritt eine JSON-Zeile an /log. Sie beginnt nach
einem Klick in die Seite, weil Ladybird play() sonst ablehnt (?klick=0 ohne Klick):
  caps, netz, vp9-360, vp9-720, av1-360, h264-360, h264-720, mse, https, blob-vp9-720 (vorab ganz geladen: misst das Dekodieren ohne Netz).
Clips (je 30 s, 30 Bilder/s, Ton 440 Hz): vp9-360.webm vp9-720.webm av1-360.webm h264-360.mp4 h264-720.mp4 mse-v.webm mse-a.webm.
Je Clip: spielen (--play s), Pause 2 s (Zeit muss stehen), Sprung auf 20 s, Bilder aus getVideoPlaybackQuality.
Die Bildrate nur mit einer ISO ohne seriellen Programmspiegel messen (ZehOSLinuxRunMirror aus), sonst bremst das Protokoll.
"""
import argparse, http.server, json, os, re, signal, socketserver, subprocess, sys, tarfile, time, runpy
from pathlib import Path
from urllib.parse import urlparse

ROOT = Path(__file__).resolve().parents[1]
PORT = 18080
PAGE = r"""<!doctype html><meta charset="utf-8"><title>Video #1156</title>
<body style="margin:8px;background:#fff;font:14px sans-serif"><video id=v width=640 height=360 controls></video><pre id=o></pre>
<script>
const v=document.getElementById('v'),o=document.getElementById('o'),q=new URLSearchParams(location.search);
const PLAY=+(q.get('play')||12);
const sleep=s=>new Promise(r=>setTimeout(r,s*1000));
async function log(x){x.t=Math.round(performance.now());o.textContent=JSON.stringify(x)+'\n'+o.textContent;
  try{await fetch('/log',{method:'POST',body:JSON.stringify(x)})}catch(e){}}
const T=['video/mp4','video/mp4; codecs="avc1.42E01E, mp4a.40.2"','video/mp4; codecs="avc1.4D401F"','audio/mp4; codecs="mp4a.40.2"',
 'video/mp4; codecs="av01.0.05M.08"','video/mp4; codecs="vp09.00.30.08"','audio/mp4; codecs="opus"','video/webm','video/webm; codecs="vp9, opus"',
 'video/webm; codecs="vp9"','video/webm; codecs="vp8, vorbis"','video/webm; codecs="av01.0.05M.08"','audio/webm; codecs="opus"','audio/mpeg'];
function quality(){const p=v.getVideoPlaybackQuality?v.getVideoPlaybackQuality():{};return {total:p.totalVideoFrames,dropped:p.droppedVideoFrames}}
async function caps(){const r={};for(const t of T)r[t]=[v.canPlayType(t),!!window.MediaSource&&MediaSource.isTypeSupported(t)];
  await log({step:'caps',ua:navigator.userAgent,cpus:navigator.hardwareConcurrency,mse:typeof window.MediaSource,mms:typeof window.ManagedMediaSource,
   eme:typeof navigator.requestMediaKeySystemAccess,rvfc:typeof v.requestVideoFrameCallback,types:r})}
async function run(name,set){
  let raf=0,vf=0,go=true,ev=[];const t0=performance.now();
  const on=e=>ev.push(e.type+'@'+Math.round(performance.now()-t0));
  const E=['loadedmetadata','canplay','playing','waiting','stalled','error','ended','pause','seeked'];
  E.forEach(e=>v.addEventListener(e,on));
  (function f(){raf++;if(go)requestAnimationFrame(f)})();
  if(v.requestVideoFrameCallback)(function f(){vf++;if(go)v.requestVideoFrameCallback(f)})();
  const r={step:name};
  try{
    await set();
    let play='ok';await Promise.race([v.play().catch(e=>{play=e.name+': '+e.message}),sleep(20).then(()=>{if(v.currentTime==0)play='Zeitlimit'})]);
    r.play=play;r.start_ms=Math.round(performance.now()-t0);
    if(play=='ok'){
      await sleep(1);const c0=v.currentTime,p0=performance.now(),q0=quality(),r0=raf,f0=vf;
      await sleep(PLAY/2);await log({step:name+':spielt',time:v.currentTime});await sleep(PLAY/2);
      const s=(performance.now()-p0)/1000,q1=quality();
      Object.assign(r,{size:v.videoWidth+'x'+v.videoHeight,duration:v.duration,wall:+s.toFixed(2),media:+(v.currentTime-c0).toFixed(2),
        frames:q1.total-q0.total,dropped:q1.dropped-q0.dropped,raf_fps:+((raf-r0)/s).toFixed(1),rvfc_fps:+((vf-f0)/s).toFixed(1)});
      v.pause();await sleep(.5);const a=v.currentTime;await sleep(2);r.paused_drift=+(v.currentTime-a).toFixed(3);
      v.currentTime=20;await sleep(3);r.seek_to=v.currentTime;r.seeking=v.seeking;
      await Promise.race([v.play(),sleep(5)]);await sleep(2);r.after_seek=v.currentTime;v.pause();
    }
  }catch(e){r.exception=String(e)}
  if(v.error)r.error=v.error.code+': '+v.error.message;
  r.network=v.networkState;r.ready=v.readyState;r.events=ev;go=false;E.forEach(e=>v.removeEventListener(e,on));await log(r);
}
async function mse(){const ms=new MediaSource();v.src=URL.createObjectURL(ms);await new Promise(r=>ms.addEventListener('sourceopen',r,{once:true}));
  for(const [f,t] of [['mse-v.webm','video/webm; codecs="vp9"'],['mse-a.webm','audio/webm; codecs="opus"']]){
    const b=ms.addSourceBuffer(t),d=await(await fetch('/m/'+f)).arrayBuffer();
    for(let i=0;i<d.byteLength;i+=262144){b.appendBuffer(d.slice(i,i+262144));await new Promise((r,x)=>{b.addEventListener('updateend',r,{once:true});b.addEventListener('error',()=>x('SourceBuffer error '+f),{once:true})})}}
  ms.endOfStream()}
(async()=>{v.muted=q.get('muted')=='1';
 if(q.get('klick')!='0'){o.textContent='Klick startet';await new Promise(r=>document.addEventListener('click',r,{once:true}))}
 for(const s of (q.get('t')||'caps').split(',')){
  if(s=='caps')await caps();
  else if(s=='netz'){const t=performance.now(),n=(await(await fetch('/m/vp9-360.webm?'+Math.random())).arrayBuffer()).byteLength,d=(performance.now()-t)/1000;
   await log({step:s,bytes:n,sekunden:+d.toFixed(2),KiB_s:Math.round(n/1024/d)})}
  else if(s=='mse')await run(s,mse);
  else if(s=='https')await run(s,()=>{v.src='https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.webm'});
  else if(s.startsWith('blob-')){const b=await(await fetch('/m/'+s.slice(5)+'.webm')).blob();await run(s,()=>{v.src=URL.createObjectURL(b)})}
  else await run(s,()=>{v.src='/m/'+s+(s.startsWith('h264')?'.mp4':'.webm')});}
 await log({step:'fertig'})})();
</script>"""


def tools():
    return runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))["load_tools"]()


def boot(args, disk: Path, work: Path, extra=None):
    t = tools()
    port = t.free_port()
    vm = t.start_qemu(args.iso.resolve(), disk, work, port, "kvm", None, memory=args.memory, extra=extra)
    guest = t.Guest(work, port, "", time.monotonic())
    (work / "vm.json").write_text(json.dumps({"pid": vm.pid, "port": port}))
    guest.wait("Desktop ist bereit", 240)
    guest.connect()
    return vm, guest


def prep(args):
    args.work.mkdir(parents=True)
    bundle, disk = args.work / "leer.tar", args.work / "data.qcow2"
    (args.work / "leer.txt").write_text("leer\n")
    with tarfile.open(bundle, "x") as archive:
        archive.add(args.work / "leer.txt", arcname="leer.txt")
        for path in sorted(args.repo.iterdir()) if args.repo else ():
            archive.add(path, arcname=path.name)
    subprocess.run([sys.executable, str(ROOT / "scripts/linux-root-disk.py"), str(bundle), str(disk), "--dest", "testrepo",
                    "--free-mib", "1500", "--work", str(args.work)], check=True)
    bundle.unlink()
    source = "--from /data/testrepo " if args.repo else ""
    vm, guest = boot(args, disk, args.work)
    try:
        guest.login(first=True)
        guest.shell()
        guest.dhcp()
        guest.pkg(f"update {source}".strip(), "Katalog geladen")
        guest.pkg(f"install {source}ladybird", "ladybird 0.0.0-", 1500)
        guest.shot("installiert")
        guest.desktop()
        time.sleep(5)
    finally:
        guest.qmp.quit()
        vm.wait(30)
    print("PREP PASS", disk)


def start(args):
    args.work.mkdir(parents=True)
    disk = args.work / "data.qcow2"
    command, environment = tools().qemu_img()
    subprocess.run([*command, "create", "-q", "-f", "qcow2", "-F", "qcow2", "-b", str(args.disk.resolve()), str(disk)], check=True, env=environment)
    _, guest = boot(args, disk, args.work, ["-audiodev", f"wav,id=a0,path={args.work / 'ton.wav'}", "-device", "intel-hda",
                                            "-device", "hda-duplex,audiodev=a0"])
    time.sleep(2)  # der einzige Benutzer ist vorgewaehlt, das Feld nimmt nur das Kennwort
    mark = guest.mark()
    guest.qmp.line("testkennwort1")
    guest.wait("Benutzer angemeldet.", 60, mark)
    time.sleep(1)
    guest.shell()
    guest.dhcp()
    guest.desktop()
    mark = guest.mark()
    guest.launch("ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 60, mark)
    time.sleep(12)
    guest.qmp.shot(args.work / "start.png")
    os._exit(0)  # QEMU laeuft weiter


def serve(args):
    class Handler(http.server.BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *a):
            pass

        def answer(self, code, body=b"", kind="text/html", extra=()):
            self.send_response(code)
            for k, v in (("Content-Type", kind), ("Content-Length", str(len(body))), ("Accept-Ranges", "bytes"), *extra):
                self.send_header(k, v)
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            path = urlparse(self.path).path
            if path == "/v.html":
                return self.answer(200, PAGE.encode())
            file = args.media / Path(path).name
            if not path.startswith("/m/") or not file.is_file():
                return self.answer(404)
            data = file.read_bytes()
            kind = "video/mp4" if file.suffix == ".mp4" else "video/webm"
            found = re.match(r"bytes=(\d+)-(\d*)", self.headers.get("Range", ""))
            if found:
                first, last = int(found[1]), min(int(found[2] or len(data) - 1), len(data) - 1)
                return self.answer(206, data[first:last + 1], kind, (("Content-Range", f"bytes {first}-{last}/{len(data)}"),))
            self.answer(200, data, kind)

        def do_POST(self):
            body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
            with args.log.open("a") as log:
                log.write(time.strftime("%H:%M:%S ") + body.decode("utf-8", "replace") + "\n")
            self.answer(200, b"ok", "text/plain")

    class Server(socketserver.ThreadingMixIn, http.server.HTTPServer):
        daemon_threads = True
        allow_reuse_address = True

    Server(("127.0.0.1", PORT), Handler).serve_forever()


def control(args):
    vm = json.loads((args.work / "vm.json").read_text())
    if args.command == "stop":
        tools().Qmp(vm["port"]).quit()
        return
    qmp, size = tools().Qmp(vm["port"]), (1920, 1080)
    if args.command == "url":
        qmp.tap("ctrl", "l")
        time.sleep(0.6)
        qmp.text(args.values[0])
        time.sleep(0.3)
        qmp.tap("ret")
        qmp.move(8, 8, *size)
    elif args.command == "key":
        for chord in args.values:
            qmp.tap(*chord.split("+"))
            time.sleep(0.1)
    elif args.command == "click":
        qmp.click(int(args.values[0]), int(args.values[1]), *size)
    elif args.command == "wheel":
        for _ in range(int(args.values[0])):
            for down in (True, False):
                qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "wheel-down"}}]})
            time.sleep(0.1)
    elif args.command == "shot":
        qmp.shot(args.work / f"{args.values[0]}.png")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=("prep", "serve", "start", "url", "key", "click", "wheel", "shot", "stop"))
    parser.add_argument("values", nargs="*")
    parser.add_argument("--work", type=Path)
    parser.add_argument("--iso", type=Path)
    parser.add_argument("--disk", type=Path, help="Platte aus prep; bleibt unveraendert (Overlay)")
    parser.add_argument("--repo", type=Path, help="prep: Auszug des Branches packages als lokale Quelle statt Download im Gast")
    parser.add_argument("--memory", default="3072M")
    parser.add_argument("--media", type=Path)
    parser.add_argument("--log", type=Path)
    args = parser.parse_args()
    if args.work:
        args.work = args.work.resolve()
    {"prep": prep, "start": start, "serve": serve}.get(args.command, control)(args)


if __name__ == "__main__":
    main()
