"""Isolate the existing vocal stem, in bounded chunks. No network or model downloads."""
from pathlib import Path
import sys, wave
import numpy as np
import torch, torchaudio

torch.set_num_threads(4)
device = 'cuda' if torch.cuda.is_available() else 'cpu'
model = torchaudio.models.hdemucs_high(sources=['drums','bass','other','vocals'])
model.load_state_dict(torch.load(Path(sys.argv[3]) if len(sys.argv)>3 else Path(__file__).with_name('demucs.pt'), map_location='cpu', weights_only=True))
model.eval().to(device)
with torch.inference_mode(), wave.open(sys.argv[1]) as src, wave.open(sys.argv[2],'wb') as dst:
    assert (src.getframerate(),src.getnchannels(),src.getsampwidth()) == (44100,2,2)
    dst.setparams((1,2,16000,0,'NONE','NONE'))
    # Keep a common sample grid. The 250 ms overlap smooths edges instead of
    # truncating a syllable where two independent model windows meet.
    step, overlap, context = 264600, 11025, 22050
    pending = None
    rate = torchaudio.transforms.Resample(44100, 16000)
    total = src.getnframes()
    for start in range(0, total, step):
        left = max(0, start-context)
        src.setpos(left)
        samples = np.frombuffer(src.readframes(start-left+step+context),dtype='<i2').copy()
        x = torch.from_numpy(samples.reshape(-1,2).T).float()/32768
        ref = x.mean(0)
        mean, std = ref.mean(), ref.std(unbiased=False).clamp(min=1e-4)
        # Zero padding protects the final very short window.
        normalized = (x-mean)/std
        if normalized.shape[-1] < 44100:
            normalized = torch.nn.functional.pad(normalized,(0,44100-normalized.shape[-1]))
        y = model(normalized.unsqueeze(0).to(device))[0,-1].mean(0).cpu()*std+mean
        length = min(step, total-start)
        y = y[start-left:start-left+min(length+overlap,total-start)]
        if pending is not None:
            n = min(len(pending),length)
            alpha = torch.linspace(0,1,n)
            y[:n] = pending[:n]*(1-alpha)+y[:n]*alpha
        pending = y[length:].clone()
        result = rate(y[:length])
        dst.writeframes((result.clamp(-1,1)*32767).numpy().astype('<i2').tobytes())
