"""Offline inference for official Qwen3-ASR / ForcedAligner 0.6B weights.
Uses only torch and numpy. No remote model code or pickle loading.
"""
import os,sys,json,time,math,re,struct,wave,hashlib
from pathlib import Path
import numpy as np
import torch as T
import torch.nn.functional as F

def features(pcm):
    # Whisper 128-band Slaney log mel, unpadded frames only.
    top=15+math.log(8)/math.log(6.4)*27
    m=np.linspace(0,top,130)
    hz=np.where(m<15,m*200/3,1000*np.exp((m-15)*math.log(6.4)/27))
    slope=hz[:,None]-np.arange(201)*40
    d=np.diff(hz)[:,None]
    bank=np.maximum(0,np.minimum(-slope[:-2]/d[:-1],slope[2:]/d[1:]))
    bank*=2/(hz[2:]-hz[:-2])[:,None]
    spec=T.stft(T.from_numpy(pcm),400,160,window=T.hann_window(400),return_complex=True)
    mel=(T.from_numpy(bank).float()@spec[:,:-1].abs().square()).clamp_min(1e-10).log10()
    return (T.maximum(mel,mel.max()-8)+4)/4

class Tokens:
    def __init__(self,root):
        self.vocab=json.loads((root/'vocab.json').read_text('utf8'))
        self.rev={v:k for k,v in self.vocab.items()}
        keep=list(range(33,127))+list(range(161,173))+list(range(174,256))
        self.enc={i:chr(i) for i in keep}
        for j,i in enumerate(i for i in range(256) if i not in self.enc): self.enc[i]=chr(j+256)
        self.dec={v:k for k,v in self.enc.items()}
        self.rank={tuple(line.split()):i for i,line in enumerate((root/'merges.txt').read_text('utf8').splitlines())}
    def encode(self,s):
        out=[]
        for word in re.findall(r" ?[^\W\d_]+|\d| ?[^\s\w]+|\s+",s):
            a=[self.enc[b] for b in word.encode()]
            while len(a)>1:
                pair=min(zip(a,a[1:]),key=lambda p:self.rank.get(p,1<<30))
                if pair not in self.rank:break
                b=[];i=0
                while i<len(a):
                    if tuple(a[i:i+2])==pair:b.append(''.join(pair));i+=2
                    else:b.append(a[i]);i+=1
                a=b
            out.extend(self.vocab[x] for x in a)
        return out
    def decode(self,tokens):
        return bytes(self.dec[x] for i in tokens for x in self.rev.get(i,'')).decode('utf8','replace')

class Net:
    def __init__(self,root,limit=1800,device=None):
        root=Path(root);self.root=root
        self.tok=Tokens(root)
        self.device=device or ('cuda' if T.cuda.is_available() and limit>=680 else 'cpu')
        self.limit=limit
        self.file=root/'weights.safetensors'
        with self.file.open('rb') as f:
            n=struct.unpack('<Q',f.read(8))[0]
            if n>4000000:raise ValueError('bad model header')
            self.idx=json.loads(f.read(n));self.base=n+8
        self.align='timestamp_token_id' in json.loads((root/'config.json').read_text('utf8'))
        self.store=np.memmap(self.file,mode='c',dtype='uint8')
        self.w={}
        self.stage=''
    def tensor(self,k):
        z=self.idx['thinker.'+k]
        i,j=z['data_offsets']
        if z['dtype']!='BF16' or j-i!=2*math.prod(z['shape']):raise ValueError(k)
        return T.from_numpy(self.store[self.base+i:self.base+j]).view(T.bfloat16).view(z['shape'])
    def stage_load(self,name):
        if self.stage==name:return
        self.w.clear()
        if self.device=='cuda':T.cuda.empty_cache()
        self.stage=name
        for key in self.idx:
            if not key.startswith('thinker.'):continue
            k=key[8:]
            if k=='model.embed_tokens.weight' or (name=='enc')!=k.startswith('audio_tower.'):continue
            dev=self.device
            if name=='dec' and self.limit<1350:
                # Keep the vocabulary projection and some transformer blocks on CPU.
                if k.startswith('lm_head.') or k.startswith('model.layers.') and int(k.split('.')[2])>=max(0,(self.limit-420)//30):dev='cpu'
            if name=='enc' and self.limit<(1550 if self.align else 1100) and k.startswith('audio_tower.layers.') and int(k.split('.')[2])>=max(0,(self.limit-420)//(50 if self.align else 36)):dev='cpu'
            x=self.tensor(k)
            dtype=T.half if dev=='cuda' and name=='dec' and x.dim()>1 else T.float32
            self.w[k]=x.to(dtype=dtype,device=dev)
    def linear(self,x,k):
        w=self.w[k+'.weight']
        return F.linear(x.to(w),w,self.w.get(k+'.bias')).float()
    def audio(self,pcm):
        self.stage_load('enc')
        width,depth=(1024,24) if self.align else (896,18)
        feat=features(pcm).to(self.device)
        n=feat.size(-1);blocks=(n+99)//100
        x=F.pad(feat,(0,blocks*100-n)).view(128,blocks,100).transpose(0,1).unsqueeze(1)
        prefix='audio_tower.'
        def ln(x,k):
            return F.layer_norm(x,(width,),self.w[k+'.weight'],self.w[k+'.bias'])
        output=[]
        for v in x.split(4):
            for i in (1,2,3):
                key=prefix+'conv2d'+str(i)
                v=F.gelu(F.conv2d(v,self.w[key+'.weight'],self.w[key+'.bias'],stride=2,padding=1))
            output.append(self.linear(v.permute(0,3,1,2).flatten(2),prefix+'conv_out'))
        v=T.cat(output)
        p=T.arange(13,device=v.device)[:,None]*T.exp(T.arange(width//2,device=v.device)*(-math.log(10000)/(width//2-1)))
        v=(v+T.cat([p.sin(),p.cos()],1)).flatten(0,1)[:13*(blocks-1)+((n-1)%100)//8+1]
        for i in range(depth):
            k=prefix+'layers.'+str(i)+'.'
            v=v.to(self.w[k+'fc1.weight'].device)
            u=ln(v,k+'self_attn_layer_norm')
            q,key,val=[self.linear(u,k+'self_attn.'+l+'_proj').view(-1,width//64,64).transpose(0,1) for l in 'qkv']
            ctx=T.cat([T.bmm((T.bmm(a,b.transpose(1,2))/8).softmax(-1),c) for a,b,c in zip(q.split(104,1),key.split(104,1),val.split(104,1))],1)
            v=v+self.linear(ctx.transpose(0,1).reshape(-1,width),k+'self_attn.out_proj')
            v=v+self.linear(F.gelu(self.linear(ln(v,k+'final_layer_norm'),k+'fc1')),k+'fc2')
        v=ln(v.to(self.device),prefix+'ln_post')
        return self.linear(F.gelu(self.linear(v,prefix+'proj1')),prefix+'proj2').cpu()

    def decode(self,emb,language,words=None):
        self.stage_load('dec')
        enc=self.tok.encode
        if self.align:
            start=[151669];end=[151670]
            for word in words:end+=enc(word)+[151705,151705]
        else:
            start=[151644]+enc("system\n")+[151645,198,151644]+enc("user\n")+[151669]
            end=[151670,151645,198,151644]+enc("assistant\n")
            if language:end+=enc("language "+language)+[151704]
        embedding=self.tensor('model.embed_tokens.weight')
        x=T.cat([embedding[start].float(),emb,embedding[end].float()])
        total=x.size(0);maxout=1 if self.align else min(192,emb.size(0)//2+36)
        if total>1300:raise ValueError('input too long')
        kv={};out=[];mask={};rot={}
        def norm(y,k):
            return y*(y.square().mean(-1,keepdim=True)+1e-6).rsqrt()*self.w[k+'.weight']
        for step in range(maxout):
            base=0 if step==0 else total+step-1
            length=len(x)
            for i in range(28):
                k='model.layers.'+str(i)+'.';att=k+'self_attn.'
                dev=self.w[k+'input_layernorm.weight'].device
                if dev not in rot:
                    theta=T.arange(total+maxout,device=dev)[:,None]*(1000000.**(-T.arange(64,device=dev)/64))
                    theta=theta.repeat(1,2).unsqueeze(1)
                    rot[dev]=(theta.cos(),theta.sin())
                    mask[dev]=T.full((total,total),float('-inf'),device=dev).triu(1)
                cos,sin=rot[dev]
                def rope(z):
                    return z*cos[base:base+length]+T.cat([-z[...,64:],z[...,:64]],-1)*sin[base:base+length]
                x=x.to(dev);u=norm(x,k+'input_layernorm')
                q=rope(norm(self.linear(u,att+'q_proj').view(length,16,128),att+'q_norm'))
                key=rope(norm(self.linear(u,att+'k_proj').view(length,8,128),att+'k_norm'))
                val=self.linear(u,att+'v_proj').view(length,8,128)
                if step:
                    key=T.cat([kv[i][0],key]);val=T.cat([kv[i][1],val])
                if not self.align:kv[i]=(key,val)
                a=T.bmm(q.transpose(0,1),key.repeat_interleave(2,1).permute(1,2,0))*(128**-.5)
                if not step:a+=mask[dev]
                z=T.bmm(a.softmax(-1),val.repeat_interleave(2,1).transpose(0,1))
                x=x+self.linear(z.transpose(0,1).reshape(length,2048),att+'o_proj')
                u=norm(x,k+'post_attention_layernorm')
                x=x+self.linear(F.silu(self.linear(u,k+'mlp.gate_proj'))*self.linear(u,k+'mlp.up_proj'),k+'mlp.down_proj')
            if self.align:x=x[[len(start)+len(emb)+j for j,t in enumerate(end) if t==151705]]
            else:x=x[-1:]
            x=norm(x.to(self.device),'model.norm')
            logits=self.linear(x,'lm_head')
            if not T.isfinite(logits).all():raise ValueError('inference overflow')
            if self.align:return (logits.argmax(-1)*80).view(-1,2).tolist()
            next_id=int(logits.argmax())
            if next_id in (151645,151643):break
            if next_id==151704:out=[]
            else:out.append(next_id)
            repeat=next((n for n in range(1,9) if len(out)>=n*4 and out[-n:]*4==out[-4*n:]),0)
            if repeat:
                del out[-3*repeat:];break
            x=embedding[[next_id]].float()
        return self.tok.decode(out).strip()

LABEL={'zh':'Chinese','ja':'Japanese','en':'English','ko':'Korean','de':'German','fr':'French','es':'Spanish','it':'Italian','pt':'Portuguese','ru':'Russian','yue':'Cantonese'}
def spans(text):
    return re.findall(r'[\u3400-\u9fff\u3040-\u30ff\uac00-\ud7af]|[^\W_]+',text)
def time_rows(toks,ms,off,duration,text):
    valid=[]
    for word,(a,b) in zip(toks,ms):
        if a<0 or a>=duration or b<a or b>duration+400:continue
        if valid and a<valid[-1][0]:continue
        valid.append((a,min(duration,b),word))
    if len(valid)<max(2,len(toks)*.7):return [(off,off+duration,text)]
    rows=[];i=0
    while i<len(valid):
        a=valid[i][0];j=i+1
        while j<len(valid) and valid[j][0]-valid[j-1][1]<550 and valid[j][0]-a<3500 and j-i<13:j+=1
        b=min(valid[j][0] if j<len(valid) else duration,max(a+120,valid[j-1][1]))
        if b>a:rows.append((off+a,off+b,' '.join(r[2] for r in valid[i:j])))
        i=j
    return rows
def transcribe(root,clips,limit,device=None):
    net=Net(root/'asr',limit,device)
    # Encode each window once; unload the encoder before the decoder.
    encoded=[net.audio(pcm) for pcm,lang in clips]
    texts=[net.decode(e,LABEL.get(lang,'')) for e,(_,lang) in zip(encoded,clips)]
    del net
    if T.cuda.is_available():T.cuda.empty_cache()
    return texts
def synchronize(root,clips,texts,limit,device=None):
    net=Net(root/'align',limit,device)
    batches=[spans(t) for t in texts]
    encoded=[net.audio(clips[i][0]) if w else None for i,w in enumerate(batches)]
    timing=[net.decode(e,'',w) if w else [] for e,w in zip(encoded,batches)]
    del net
    if T.cuda.is_available():T.cuda.empty_cache()
    return timing

def main():
    root=Path(sys.argv[1]);wav=sys.argv[2];lang=sys.argv[3]
    T.set_num_threads(max(1,min(4,(os.cpu_count() or 2)//2)))
    with wave.open(wav,'rb') as f:
        if (f.getnchannels(),f.getframerate(),f.getsampwidth())!=(1,16000,2) or f.getnframes()>600*16000:
            raise ValueError("Expected mono 16kHz PCM, up to ten minutes")
        samples=np.frombuffer(f.readframes(f.getnframes()),dtype='<i2').astype('f')/32768
    clips=[(samples[i:i+384000],lang) for i in range(0,len(samples),384000) if len(samples)-i>=8000]
    if not clips:return
    gpu=T.cuda.is_available()
    free=(T.cuda.mem_get_info()[0]>>20) if gpu else 0
    limit=1650 if free>=1570 else 820 if free>=830 else 680 if free>=570 else 0
    def run(fn,*params):
        try:return fn(root,*params,limit)
        except RuntimeError:
            if not limit:raise
        T.cuda.empty_cache()
        return fn(root,*params,0,'cpu')
    texts=run(transcribe,clips)
    timings=run(synchronize,clips,texts)
    def stamp(t):
        return f'{t//3600000:02}:{t//60000%60:02}:{t//1000%60:02},{t%1000:03}'
    rows=[]
    for i,((part,_),s,t) in enumerate(zip(clips,texts,timings)):
        if not s or not t:continue
        group=time_rows(spans(s),t,24000*i,len(part)//16,s)
        # No unverified whole-window spans when alignment is inconsistent.
        for a,b,line in group:
            if 100<=b-a<=11000:
                rows.append(stamp(a)+' --> '+stamp(b)+'\n'+line.replace('\n',' ').replace('\r',' '))
    sys.stdout.buffer.write('\n\n'.join(rows).encode('utf8'))
if __name__=='__main__':
    with T.inference_mode():main()

