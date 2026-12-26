"""Local only. No media leaves the machine and only voice vectors are retained."""
import os, sys, json, subprocess, hashlib
from pathlib import Path
import numpy as np
import torch, torchaudio, onnxruntime as ort
import cv2

root = Path(__file__).resolve().parent
cfg = json.loads(sys.stdin.buffer.read().decode('utf-8-sig'))
video, ff = cfg['file'], cfg['ff']
begin, length = cfg['start'], cfg['length']
db = Path(cfg['db']) / cfg['room']
db.mkdir(parents=True, exist_ok=True)
torch.set_num_threads(3)
cv2.setNumThreads(1)
opt = ort.SessionOptions()
opt.intra_op_num_threads = 2
session = ort.InferenceSession(str(root/'voice.onnx'),opt,providers=['CPUExecutionProvider'])

def decode(path, t, duration, rate, channels):
    p=subprocess.run([ff,'-nostdin','-v','error','-ss',str(max(0,t)),'-i',str(path),'-vn','-t',str(duration),'-ac',str(channels),'-ar',str(rate),'-f','f32le','-'],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,timeout=40)
    return torch.from_numpy(np.frombuffer(p.stdout,dtype='<f4').copy().reshape(-1,channels).T)

def norm(x):
    return x/(np.linalg.norm(x)+1e-10)

def embed(x):
    mel=torchaudio.compliance.kaldi.fbank(x.reshape(1,-1)*32768,num_mel_bins=80,sample_frequency=16000,dither=0)
    a=(mel-mel.mean(0)).unsqueeze(0).numpy()
    return norm(session.run(None,{session.get_inputs()[0].name:a})[0].flatten())

def motion():
    # Sparse foreground motion relative to the background. Camera pans and cuts don't count.
    cap=cv2.VideoCapture(video)
    scores=[]
    for f in (.2,.42,.64,.82):
        cap.set(cv2.CAP_PROP_POS_MSEC,1000*(begin+length*f))
        last=None
        for j in range(11):
            ok,frame=cap.read()
            if not ok: break
            if j%5:continue
            gray=cv2.cvtColor(cv2.resize(frame,(224,126)),cv2.COLOR_BGR2GRAY)
            if last is not None:
                flow=cv2.calcOpticalFlowFarneback(last,gray,None,.5,3,15,3,5,1.2,0)
                edges=np.hstack((flow[:,:44],flow[:,-44:])).reshape(-1,2)
                move=np.linalg.norm(flow-np.median(edges,0),axis=2)
                if np.median(abs(gray.astype(float)-last))<32:
                    scores.append(float(np.mean(move[28:118,62:162]>2)))
            last=gray
    cap.release()
    return round(float(np.median(scores)),3) if len(scores)>=4 else None

device='cuda' if torch.cuda.is_available() else 'cpu'
model=torchaudio.models.hdemucs_high(sources=['drums','bass','other','vocals'])
model.load_state_dict(torch.load(Path(os.environ.get('KIRA_DEMUCS',root/'demucs.pt')),map_location='cpu',weights_only=True))
model.eval().to(device)
@torch.inference_mode()
def voices(path,start,duration):
    vectors=[]
    for f in (.23,.5,.77):
        x=decode(path,start+f*duration-3,6,44100,2)
        if x.shape[1]<44100*5:continue
        sd=x.mean(0).std()
        if sd<.001:continue
        mix=(x-x.mean())/sd
        v=model(mix.unsqueeze(0).to(device))[0,3].mean(0).cpu()
        if v.std()<.1:continue
        vectors.append(embed(torchaudio.functional.resample(v,44100,16000)))
    return vectors

def similarity(a,b):
    if len(a)<2 or len(b)<2:return None
    return round(float(np.median(np.array(a)@np.array(b).T)),3)

# A verified, single-speaker sample always takes priority over unverified room candidates.
profiles=[]
for file in sorted(db.glob('*.wav'))[:4]:
    sample=decode(file,0,24,16000,1).flatten()
    for part in sample.split(6*16000):
        if len(part)>=4*16000 and part.std()>.004:profiles.append(embed(part))
earlier=decode(video,begin-36,24,16000,1).flatten() if begin>=36 else []
if len(earlier)>=20*16000:
    pool=[embed(x) for x in earlier.split(6*16000) if len(x)>=80000 and x.std()>.004]
    if len(pool)>=3 and np.median((np.array(pool)@np.array(pool).T)[np.triu_indices(len(pool),1)])>.55:
        key=hashlib.sha256((video+str(begin)).encode()).hexdigest()[:16]
        if len(list(db.glob('candidate-*.npy')))<12:np.save(db/('candidate-'+key+'.npy'),norm(np.mean(pool,0)))
candidates=[np.load(p,allow_pickle=False) for p in db.glob('candidate-*.npy')]
sing=voices(video,begin,length)
original=[]
if cfg.get('reference'):
    p=cfg['reference']
    dur=cfg['duration']
    if dur>30:original=voices(p,0,dur)
print(json.dumps(dict(host=similarity(sing,profiles),candidate=similarity(sing,candidates),original=similarity(sing,original),motion=motion(),windows=len(sing),refs=len(profiles),candidates=len(candidates))))
