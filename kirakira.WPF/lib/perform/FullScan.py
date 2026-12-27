"""Timeline matcher. Full-duration audio envelope and video keyframes."""
import zipfile
import os, sys, json, re, tempfile, subprocess, hashlib, time
from pathlib import Path
os.environ["OPENBLAS_NUM_THREADS"]="1"
import numpy as np
# The bundled CPU runtime ships NumPy. Keep correlation linear (zero padding)
# and take only the eight strongest non-adjacent candidate offsets.
def correlate(x, y):
    n = len(x) + len(y) - 1
    size = 1 << (n - 1).bit_length()
    spectrum = np.fft.rfft(x, size) * np.fft.rfft(y[::-1], size)
    return np.fft.irfft(spectrum, size)[:n]

def find_peaks(x, distance, height=-np.inf):
    mid = x[1:-1]
    candidates = np.flatnonzero((mid >= height) & (mid > x[:-2]) & (mid >= x[2:])) + 1
    selected = []
    for pos in candidates[np.argsort(x[candidates])[::-1]]:
        if all(abs(pos - prev) >= distance for prev in selected):
            selected.append(pos)
            if len(selected) == 8:
                break
    return np.asarray(selected, dtype=int),

parent=os.getppid()
if os.name=="nt":
    import ctypes
    ctypes.windll.kernel32.OpenProcess.restype=ctypes.c_void_p
    parent_handle=ctypes.c_void_p(ctypes.windll.kernel32.OpenProcess(0x100000,False,parent))
ROOT=Path(__file__).resolve().parent
CACHE=Path(os.environ['LOCALAPPDATA'])/'kirakira'/'alignment-cache'
HZ=50

def say(*args):
    print(*args,sep="\t",flush=True)

def fingerprint(path):
    s=path.stat()
    key=hashlib.sha256(f"v3|{path}|{s.st_size}|{s.st_mtime_ns}".encode()).hexdigest()
    return CACHE/(key+'.npz')

def features(stem,dest):
    pcm=Path(str(stem)+'.pcm')
    energy=[]
    if pcm.exists() and pcm.stat().st_size>80:
        v=np.memmap(pcm,'int16','r')
        for k in range(0,len(v),400000):
            part=v[k:k+400000]
            z=part[:len(part)//40*40].reshape(-1,40).astype(np.float32)
            energy.append(np.log1p(z.std(axis=1)))
        del v,part
    e=np.concatenate(energy) if energy else np.zeros(0,np.float32)
    if e.size:
        e-=np.convolve(np.pad(e,37,mode='symmetric'),np.full(75,1./75),mode='valid')
        e=np.clip(e,-2,2)
    with open(str(stem)+'.info','rb') as lines:
        t=np.array([float(m[1]) for line in lines if (m:=re.search(rb'\bn:\s*\d+.*?pts_time:([0-9.eE+-]+)',line))])
    g=np.fromfile(str(stem)+'.gray',np.uint8).reshape(-1,160)
    if len(t)!=len(g) or not len(t):raise ValueError("视频关键帧或时间戳读取不完整")
    tmp=dest.with_suffix('.'+str(os.getpid())+'.tmp.npz')
    np.savez_compressed(tmp,e=e,t=t,g=g)
    os.replace(tmp,dest)

def scan(ff,p,has_sound,duration,index):
    dest=fingerprint(p)
    if dest.exists():
        try:
            with np.load(dest,allow_pickle=False) as f:
                e,t,g=f['e'],f['t'],f['g']
                if (g.shape==(len(t),160) and len(t) and np.all(np.isfinite(t))
                        and np.all(np.diff(t)>=0) and np.all(np.isfinite(e))
                        and (not has_sound or len(e)>0)):
                    return e,t,g.astype(np.float32),duration
        except (OSError,ValueError,KeyError,EOFError,zipfile.BadZipFile):
            pass
    with tempfile.TemporaryDirectory(dir=CACHE) as d:
        stem=Path(d)/'sample'
        cmd=[ff,'-nostdin','-hide_banner','-nostats','-progress','pipe:1','-skip_frame','nokey','-threads','2','-i',str(p),
            '-map','0:v:0','-vf','scale=16:10:flags=area,format=gray,showinfo','-vsync','0','-f','rawvideo',str(stem)+'.gray']
        if has_sound:cmd+=['-map','0:a:0','-ac','1','-ar','2000','-af','aresample=async=1:first_pts=0','-f','s16le',str(stem)+'.pcm']
        with open(str(stem)+'.info','wb') as log:
            with subprocess.Popen(cmd,stdout=subprocess.PIPE,stderr=log,creationflags=subprocess.CREATE_NO_WINDOW) as proc:
                try:
                    for line in proc.stdout:
                        if os.name=="nt":
                            import ctypes
                            if ctypes.windll.kernel32.WaitForSingleObject(parent_handle,0)==0:raise InterruptedError()
                        if line.startswith(b'out_time_us=') and line[12:].strip().isdigit():
                            say('P',index,min(99,int(float(line[12:])/10000/duration)))
                finally:
                    if proc.poll() is None:
                        try:proc.wait(timeout=2)
                        except subprocess.TimeoutExpired:proc.kill()
                if proc.wait():raise ValueError("解码失败，请检查原片")
        features(stem,dest)
        if fingerprint(p)!=dest:raise ValueError("录播仍在写入，请完成录制后重试")
    with np.load(dest) as f:
        return f['e'],f['t'],f['g'].astype(np.float32),duration

def picture(a,b,d,begin,end):
    # Match the nearest samples on either side of each keyframe. Different
    # encoders often put keyframes on different sides of a camera cut.
    _,ta,ga,_=a
    _,tb,gb,_=b
    ids=np.flatnonzero((tb>=begin)&(tb<end))
    if not len(ids):return 0,0
    j=tb[ids]+d
    k=np.searchsorted(ta,j)
    err=np.full(len(j),255.)
    for off in [-1,0]:
        l=np.clip(k+off,0,len(ta)-1)
        delta=np.abs(ga[l]-gb[ids]).mean(axis=1)
        err=np.minimum(err,np.where(abs(ta[l]-j)<5.1,delta,255.))
    return float(np.mean(err<22)),float(np.median(err))

def video_candidates(a,b):
    # Sample a time series of coarse image changes. Use all keyframes,
    # including recordings with no audio track.
    def signal_for(z):
        _,t,g,duration=z
        pos=np.arange(0,duration,.5)
        sel=np.clip(np.searchsorted(t,pos,side='right')-1,0,len(g)-1)
        z=g[sel].reshape(len(pos),2,5,4,4).mean(axis=(2,4))
        return np.diff(z.reshape(len(pos),8),axis=0)
    x,y=signal_for(a),signal_for(b)
    if min(len(x),len(y))<5:return []
    c=sum(correlate(u,v) for u,v in zip(x.T,y.T))
    peaks=find_peaks(c,distance=3)[0]
    return [(i+1-len(y))*.5 for i in peaks[np.argsort(c[peaks])[-6:]] if c[i]>0]

def short_match(a,b):
    # Check both orientations, including non-adjacent and out-of-order files.
    # Require a unique audio peak AND timestamp-aligned pictures. This covers
    # short GOPs which were excluded by the six-second long-match gate.
    x,y=a[0],b[0]
    if min(len(x),len(y))<HZ:return []
    limit=min(len(x),len(y),8*HZ)
    u,v=x[-limit:].astype('d'),y[:limit].astype('d')
    n=np.arange(HZ,limit+1)
    cross=np.correlate(u,v,'full')[2*limit-1-n]
    aa=np.cumsum(u[::-1]**2)[n-1]
    bb=np.cumsum(v**2)[n-1]
    rho=cross/np.sqrt(1.e-7+aa*bb)
    possible=np.flatnonzero((rho>.78)&(np.minimum(aa,bb)>n*.004))
    out=[]
    for idx in possible[np.argsort(rho[possible])[::-1][:12]]:
        k=int(n[idx])
        d=(len(x)-k)/HZ
        end=min(a[3]-d,b[3])
        if end<.9:continue
        ids=np.flatnonzero((b[1]>=0)&(b[1]<end))
        if not len(ids):continue
        times=b[1][ids]+d
        near=np.searchsorted(a[1],times)
        errors=np.full(len(ids),255.)
        for offset in (-1,0):
            ix=np.clip(near+offset,0,len(a[1])-1)
            diff=np.abs(a[2][ix]-b[2][ids]).mean(axis=1)
            errors=np.minimum(errors,np.where(abs(a[1][ix]-times)<.09,diff,255.))
        if (errors<7).mean()<.8 or (len(ids)==1 and (errors[0]>2 or rho[idx]<.93)):continue
        # Reject a single shared transient surrounded by unrelated audio.
        blocks=np.array_split(np.arange(k),3)
        scores=[np.dot(u[-k:][j],v[j])/(1.e-7+np.linalg.norm(u[-k:][j])*np.linalg.norm(v[j])) for j in blocks]
        if sum(r>.58 for r in scores)<2 or min(scores)<-.1:continue
        pic=float((errors<7).mean())
        out.append((.65*rho[idx]+.35*pic,d,end,float(rho[idx]),pic,1.,0,3))
    return out

def aligned_frames(ff,paths,d,lo,hi):
    # Different GOPs can sample opposite sides of every cut in a fast scene.
    # Only for a strong audio match, decode at identical times on both clocks.
    span=hi-lo
    length=min(5.,span-.15)
    if length<1:return 0.
    def sample(p,start):
        cmd=[ff,'-nostdin','-v','error','-ss',f'{start:.6f}','-threads','2',
             '-i',str(p),'-t',f'{length:.6f}','-map','0:v:0','-an','-vf',
             'fps=4,scale=32:18:flags=area,format=gray','-f','rawvideo','pipe:1']
        with subprocess.Popen(cmd,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
                              creationflags=subprocess.CREATE_NO_WINDOW) as proc:
            try:
                data,_=proc.communicate(timeout=60)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.communicate()
                return None
        if proc.returncode or len(data)%576:return None
        return np.frombuffer(data,np.uint8).reshape(-1,576).astype('f')
    quality=[]
    for at in np.linspace(lo+.05,hi-length-.05,3 if span>=14 else 1):
        x,y=sample(paths[0],at+d),sample(paths[1],at)
        if x is None or y is None:return 0.
        n=min(len(x),len(y))
        if n<max(4,3*length):return 0.
        # Ignore uniform black frames as evidence of a duplicate.
        keep=(x[:n].std(axis=1)>5)&(y[:n].std(axis=1)>5)
        if keep.sum()<3:continue
        quality.append(float((np.abs(x[:n]-y[:n]).mean(axis=1)[keep]<14).mean()))
    return min(quality) if quality else 0.

def match(a,b,verify=None):
    # d is the start of b on a's clock. Search every possible offset with
    # normalized cross-correlation, then inspect all windows along each match.
    x,y=a[0],b[0]
    candidates=[]
    if min(len(x),len(y))>=HZ:
        c=correlate(x,y)
        lag=np.arange(len(c))-len(y)+1
        left=np.maximum(lag,0);right=np.minimum(len(x),len(y)+lag)
        def sums(v):return np.r_[0.,np.cumsum(v*v,dtype='d')]
        xx,yy=sums(x),sums(y)
        n=right-left
        rho=c/np.sqrt(1.e-7+(xx[right]-xx[left])*(yy[right-lag]-yy[left-lag]))
        rho[n<min(6*HZ,.8*min(len(x),len(y)))]=0
        peaks=find_peaks(rho,height=.28,distance=HZ//2)[0]
        candidates=[lag[i]/HZ for i in peaks[np.argsort(rho[peaks])[-8:]]]
    candidates+=video_candidates(a,b)
    best=[]
    for d in sorted(set(candidates)):
        lo=max(0,-d);hi=min(b[3],a[3]-d)
        dur=hi-lo
        if dur<min(4,.75*min(a[3],b[3])):continue
        i=max(0,round(d*HZ));j=max(0,-round(d*HZ))
        n=min(len(x)-i,len(y)-j)
        audio=0;support=0;voiced=0;bad=0
        if n>=HZ:
            u,v=x[i:i+n],y[j:j+n]
            block=max(HZ,min(6*HZ,n//2))
            idx=np.arange(0,n,block)
            dot=np.add.reduceat(u*v,idx)
            uu=np.add.reduceat(u*u,idx);vv=np.add.reduceat(v*v,idx)
            score=dot/np.sqrt(.00001+uu*vv)
            audio=float(dot.sum()/np.sqrt(.00001+uu.sum()*vv.sum()))
            mask=(uu+vv)>block*.002
            voiced=int(mask.sum())
            if voiced:
                support=float((score[mask]>.52).mean())
                bad=int((score[mask]<.22).sum())
        if voiced and (audio<.54 or support<.64):continue
        pic,err=picture(a,b,d,lo,hi)
        other=picture(b,a,-d,lo+d,hi+d)
        if other[0]>pic:pic,err=other
        if voiced:
            if pic<.47 and audio>.84 and support>.85 and bad==0 and verify:
                checked=verify(d,lo,hi)
                if checked>=.78:pic=checked
            if pic<.47 or bad>max(2,voiced*.1) or (dur<12 and audio<.74):continue
        else:
            if dur<8 or pic<.94 or err>2.5:continue
            frames=b[2][(b[1]>=lo)&(b[1]<hi)]
            if len(frames)<4 or frames.std(axis=0).mean()<6:continue
        confidence=(.65*audio+.35*pic if voiced else .8-err*.04)
        best.append((confidence,d,dur,audio,pic,support,bad,voiced))
    if not best:
        best=short_match(a,b)
        best.extend((c,-d,*rest) for c,d,*rest in short_match(b,a))
    if not best:return None
    best.sort(reverse=True)
    z=best[0]
    if any(abs(r[1]-z[1])>.5 and r[0]>z[0]-.045 for r in best[1:]):return None
    return z

def layout(features,matches):
    # Build a forest of consistent placements. Keep independent groups in
    # import order, but place related recordings on the same source clock.
    n=len(features)
    adj=[[] for _ in features]
    sets=[{i} for i in range(n)]
    for weight,i,j,d in sorted(matches,reverse=True):
        if sets[i] is sets[j]:continue
        adj[i].append((j,d));adj[j].append((i,-d))
        union=sets[i]|sets[j]
        for x in union:sets[x]=union
    starts=[None]*n
    offset=0.
    for root in range(n):
        if starts[root]!=None:continue
        starts[root]=0.
        stack=[root]
        while stack:
            k=stack.pop()
            for j,d in adj[k]:
                if starts[j]==None:
                    starts[j]=starts[k]+d
                    stack.append(j)
        group=sets[root]
        low=min(starts[j] for j in group)
        for j in group:starts[j]+=offset-low
        offset=max(starts[j]+features[j][3] for j in group)
    return starts

def main():
    data=json.loads(sys.stdin.buffer.read().decode('utf-8-sig'))
    CACHE.mkdir(parents=True, exist_ok=True)
    for old in CACHE.glob('*.npz'):
        try:
            if old.stat().st_mtime<time.time()-14*86400:old.unlink()
        except OSError:pass
    sources=data['files']
    clips=[]
    for i,p in enumerate(sources):
        say("P",i,0)
        clips.append(scan(data["ff"],Path(p),data["sound"][i],data["duration"][i],i))
        say("P",i,100)
    matches=[]
    for i,a in enumerate(clips):
        for j in range(i+1,len(clips)):
            say("C",i,j)
            z=match(a,clips[j],lambda d,lo,hi: aligned_frames(
                data['ff'],(sources[i],sources[j]),d,lo,hi))
            if z:
                confidence,d,dur,audio,pic,support,bad,count=z
                say("M",i,j,round(d,4),round(dur,4),round(audio,3),round(pic,3),bad,count)
                matches.append((confidence*np.sqrt(dur),i,j,d))
    positions=layout(clips,matches)
    for i,t in enumerate(positions):
        say("S",i,round(t,6))
        e,_,g,_=clips[i]
        if len(e)>=5 and np.max(np.abs(e[-5:]))<.001 and np.mean(g[-1])<10:
            say("Q",i)

if __name__=='__main__':
    try:main()
    except Exception as e:
        say('E',str(e).replace('\n',' ')[:240])
        raise
