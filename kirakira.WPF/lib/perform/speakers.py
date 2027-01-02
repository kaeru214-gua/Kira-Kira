"""Local speech embeddings. No audio or vectors are sent over the network."""
import json,sys,subprocess
from pathlib import Path
import numpy as np, torch, torchaudio, onnxruntime as ort
torch.set_num_threads(2)
root=Path(__file__).resolve().parent
cfg=json.load(sys.stdin.buffer)
opt=ort.SessionOptions()
opt.intra_op_num_threads=2
session=ort.InferenceSession(str(root/'voice.onnx'),opt,providers=['CPUExecutionProvider'])
def norm(x):
    return x/(np.linalg.norm(x)+1e-9)
def decode(path,start,duration):
    r=subprocess.run([cfg['ff'],'-v','error','-nostdin','-ss',str(start),'-i',path,'-t',str(duration),'-vn','-ac','1','-ar','16000','-f','f32le','-'],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,timeout=35,check=True)
    return torch.from_numpy(np.frombuffer(r.stdout,dtype='<f4').copy())
def embed(x):
    if len(x)<32000 or x.std()<.003:return None
    mel=torchaudio.compliance.kaldi.fbank(x.reshape(1,-1)*32768,num_mel_bins=80,sample_frequency=16000,dither=0)
    a=(mel-mel.mean(0)).unsqueeze(0).numpy()
    return norm(session.run(None,{session.get_inputs()[0].name:a})[0].flatten())
def classify(x,db):
    if not db:return dict(name='',score=0,gap=0)
    scores=np.array([x@db[k] for k in db])
    j=scores.argsort()[::-1]
    margin=scores[j[0]]-scores[j[1]] if len(j)>1 else scores[j[0]]
    threshold=.56 if len(j)>1 else .64
    return dict(name=list(db)[j[0]] if scores[j[0]]>=threshold and margin>=.13 else '',score=round(float(scores[j[0]]),3),gap=round(float(margin),3))

def reference():
    audio=decode(cfg['file'],0,32)
    pool=[v for block in audio.split(64000) if (v:=embed(block)) is not None]
    if len(pool)<2 or len(audio)<128000:return {}
    pool=np.stack(pool)
    sim=pool@pool.T
    core=sim[np.median(sim,axis=0).argmax()]
    good=pool[core>=.55]
    if len(good)<max(2,len(pool)*.67):return {}
    return dict(voice=norm(good.mean(0)).tolist())

def chorus_hint(parts, db):
    # A review hint only. Reject handoffs, duplicate profiles and three-way ties.
    if len(parts) < 2 or len(db) < 2 or any(v is None for v in parts):
        return False
    pair = None
    for sample in parts:
        scores = sorted(((float(sample @ ref), name) for name, ref in db.items()
                         if ref.shape == sample.shape), reverse=True)
        if len(scores) < 2:
            return False
        (first, a), (second, b) = scores[:2]
        if second < .51 or first-second > .09 or float(db[a] @ db[b]) > .50:
            return False
        if len(scores) > 2 and second-scores[2][0] < .09:
            return False
        if pair is not None and pair != {a, b}:
            return False
        pair = {a, b}
    return True


def group_voices():
    db={}
    if cfg.get('db') and Path(cfg['db']).is_file():
        try:
            with np.load(cfg['db'],allow_pickle=False) as z:
                db={k:norm(z[k].reshape(-1)) for k in z.files}
        except (ValueError, OSError, EOFError):
            db={}
    for item in cfg['profiles']:
        db[item['name']]=norm(np.asarray(item['voice'],dtype=np.float32))
    groups=[]
    result=[]
    # Keep one set of centroids over the selection, but never decode hours into RAM.
    audio=None
    origin=0
    for i,(a,b) in enumerate(cfg['segments']):
        if b-a<2:continue
        b=min(a+16,b)
        if audio is None or a<origin or b>origin+len(audio)/16000+.001:
            origin=a
            audio=decode(cfg['file'],a,min(120,cfg['end']-a))
        samples=audio[round((a-origin)*16000):round((b-origin)*16000)]
        parts=[embed(piece) for piece in torch.tensor_split(samples,max(1,len(samples)//48000))]
        if not parts or any(v is None for v in parts):continue
        pool=np.stack(parts)
        if cfg.get('singing') and chorus_hint(parts, db):
            result.append([i, '合唱'])
            continue
        if np.min(pool@pool.T)<.43:continue
        v=norm(pool.mean(0))
        known={k:vec for k,vec in db.items() if vec.shape==v.shape}
        match=classify(v,known)
        name=match['name']
        if name and all(float(x@known[name])>=.47 for x in parts):
            result.append([i,name])
            continue
        if not cfg['anonymous'] or match['score']>=.52:continue
        scores=np.array([v@norm(g) for g in groups])
        if len(scores) and scores.max()>=.56:
            j=int(scores.argmax())
            if len(scores)>1 and np.sort(scores)[-2]>scores[j]-.09:continue
            groups[j]+=v
        elif len(groups)<32 and (not len(scores) or scores.max()<.45):
            j=len(groups)
            groups.append(v.copy())
        else:continue
        result.append([i,'说话人 '+str(j+1)])
    return result

if 'train' in cfg:
    db={}
    for k,video in cfg['train'].items():
        blocks=[decode(video,t,30) for t in cfg['starts'][k]]
        pool=np.array([v for block in blocks for x in block.split(80000) if (v:=embed(x)) is not None])
        sim=pool@pool.T
        core=sim[np.median(sim,axis=0).argmax()]
        good=pool[core>=.55]
        if len(good)<6:raise ValueError(k)
        db[k]=norm(good.mean(0))
    np.savez(cfg['db'],**db)
    for k,video in cfg['train'].items():
        print(k,[(t,classify(x,db)) for t in cfg['tests'][k] if (x:=embed(decode(video,t,6))) is not None],flush=True)
elif cfg.get('reference'):
    print(json.dumps(reference(),allow_nan=False))
elif 'profiles' in cfg:
    print(json.dumps(group_voices()))
else:
    with np.load(cfg['db'],allow_pickle=False) as z:db={k:z[k] for k in z.files}
    audio=decode(cfg['file'],cfg['start'],cfg['length'])
    result=[]
    for a,b in cfg['segments']:
        if b-a<2:continue
        parts=[embed(x) for x in audio[int(a*16000):int(b*16000)].split(64000) if len(x)>=32000]
        if cfg.get('singing') and chorus_hint(parts, db):
            result.append([a, '合唱'])
            continue
        labels=[classify(v,db)['name'] if v is not None else '' for v in parts]
        if labels and labels[0] and len(set(labels))==1:result.append([a,labels[0]])
    print(json.dumps(result))
