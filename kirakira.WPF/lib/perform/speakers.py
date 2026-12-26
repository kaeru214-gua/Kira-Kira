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
    scores=np.array([x@db[k] for k in db])
    j=scores.argsort()[::-1]
    margin=scores[j[0]]-scores[j[1]]
    return dict(name=list(db)[j[0]] if scores[j[0]]>=.56 and margin>=.13 else '',score=round(float(scores[j[0]]),3),gap=round(float(margin),3))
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
else:
    with np.load(cfg['db'],allow_pickle=False) as z:db={k:z[k] for k in z.files}
    audio=decode(cfg['file'],cfg['start'],cfg['length'])
    result=[]
    for a,b in cfg['segments']:
        if b-a<2:continue
        parts=[embed(x) for x in audio[int(a*16000):int(b*16000)].split(64000) if len(x)>=32000]
        labels=[classify(v,db)['name'] if v is not None else '' for v in parts]
        if labels and labels[0] and len(set(labels))==1:result.append([a,labels[0]])
    print(json.dumps(result))
