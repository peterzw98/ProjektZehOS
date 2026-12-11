"""Messseite #1173 an 127.0.0.1:18373: /r.html?t=<clip,..>&w=<breite>&s=<sekunden>; Meldungen nach mess.log"""
import sys,runpy,re,http.server,socketserver,time
from pathlib import Path
from urllib.parse import urlparse
PAGE=r"""<!doctype html><meta charset=utf-8><body style="margin:0;background:#222;color:#ccc;font:12px sans-serif"><video id=v></video><pre id=o>Klick startet</pre><script>
const v=document.getElementById('v'),o=document.getElementById('o'),q=new URLSearchParams(location.search),W=+(q.get('w')||1280),S=+(q.get('s')||20);v.width=W;v.height=W*9/16;
const sl=s=>new Promise(r=>setTimeout(r,s*1000));async function log(x){o.textContent=JSON.stringify(x);try{await fetch('/log',{method:'POST',body:JSON.stringify(x)})}catch(e){}}
function st(a){a=a.slice().sort((x,y)=>x-y);const p=f=>a.length?+a[Math.min(a.length-1,Math.floor(a.length*f))].toFixed(1):0;const e=[12,18,22,28,38,55,1e9];let h=[],i=0;for(const b of e){let c=0;while(i<a.length&&a[i]<b){i++;c++}h.push(c)}return {p50:p(.5),p95:p(.95),max:p(1),h}}
(async()=>{await log({step:'bereit',w:innerWidth,h:innerHeight});await new Promise(r=>document.addEventListener('click',r,{once:true}));
for(const n of q.get('t').split(',')){const b=await(await fetch('/m/'+n+'.webm')).blob();v.src=URL.createObjectURL(b);let e='ok';await v.play().catch(x=>e=''+x);await sl(3);
let R=[],F=[],M=[],lr=0,lf=0,lm=-1,go=true;(function f(){const t=performance.now();if(lr)R.push(t-lr);lr=t;if(go)requestAnimationFrame(f)})();
if(v.requestVideoFrameCallback)(function f(now,m){if(m){const t=performance.now();if(lf){F.push(t-lf);M.push((m.mediaTime-lm)*1000)}lf=t;lm=m.mediaTime}if(go)v.requestVideoFrameCallback(f)})();
const q0=v.getVideoPlaybackQuality(),t0=performance.now(),c0=v.currentTime;await log({step:'start',clip:n});await sl(S);go=false;const q1=v.getVideoPlaybackQuality(),s=(performance.now()-t0)/1000;
await log({step:'ergebnis',clip:n,play:e,s:+s.toFixed(1),media:+(v.currentTime-c0).toFixed(2),total:q1.totalVideoFrames-q0.totalVideoFrames,dropped:q1.droppedVideoFrames-q0.droppedVideoFrames,raf:+(R.length/s).toFixed(1),rafI:st(R),rvfc:+(F.length/s).toFixed(1),rvfcI:st(F),mediaStep:st(M)});v.pause();await sl(1)}
await log({step:'fertig'})})();</script>"""
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(s,*a):pass
    def a(s,c,b=b'',k='text/html'):
        s.send_response(c);s.send_header('Content-Type',k);s.send_header('Content-Length',str(len(b)));s.end_headers();s.wfile.write(b)
    def do_GET(s):
        p=urlparse(s.path).path
        if p=='/r.html':return s.a(200,PAGE.encode())
        f=Path('media')/Path(p).name
        s.a(200,f.read_bytes(),'video/webm') if p.startswith('/m/') and f.is_file() else s.a(404)
    def do_POST(s):
        b=s.rfile.read(int(s.headers.get('Content-Length',0)));open('mess.log','a').write(time.strftime('%H:%M:%S ')+b.decode()+'\n');s.a(200,b'ok','text/plain')
class S(socketserver.ThreadingMixIn,http.server.HTTPServer):daemon_threads=True;allow_reuse_address=True
S(('127.0.0.1',18373),H).serve_forever()
