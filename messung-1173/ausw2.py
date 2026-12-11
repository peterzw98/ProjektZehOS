# ausw2.py <praefix> <staende>: wie ausw.py, aber ohne feste Schwelle: zusammenhaengende Fenster ab 80 Abgaben, erstes und letztes (Anlauf, Auslauf) weg
import re,json,glob,statistics as st,sys
for k in sys.argv[2:]:
    R=[]
    for f in sorted(glob.glob(f'{sys.argv[1]}-{k}-*.log')):
        t=open(f).read(); m=re.search(r'(\{"step":"ergebnis".*\})',t)
        if not m: print(f,'OHNE ERGEBNIS'); continue
        e=json.loads(m[1]); w=[(int(x[1]),int(x[2]),int(x[3]),int(x[4])/10) for x in re.finditer(r'ms=(\d+) abgegeben=(\d+) gezeigt=(\d+).*?abgabe-bis-anzeige (\d+)/(\d+)/',t)]
        best=[];cur=[]
        for x in w+[(1,0,0,0)]:
            if x[1]>=80: cur.append(x)
            else:
                if len(cur)>len(best): best=cur
                cur=[]
        best=best[1:-1]
        R.append((st.mean(x[2]*1000/x[0] for x in best),e['rvfc'],e['raf'],e['rvfcI']['p95'],e['rvfcI']['max'],e['dropped'],st.mean(x[3] for x in best),int(re.search(r'qemu-cpu=(\d+)',t)[1]),len(best)))
    print(k,'n=',len(R))
    for n,i in (('gezeigt/s',0),('rvfc/s',1),('raf/s',2),('rvfc p95 ms',3),('rvfc max ms',4),('verloren',5),('Abgabe-Anzeige ms',6),('qemu-cpu %',7),('Fenster',8)):
        v=[r[i] for r in R]; print(f'  {n:18} Median {st.median(v):6.1f}  {min(v):.1f}-{max(v):.1f}   {[round(x,1) for x in v]}')
