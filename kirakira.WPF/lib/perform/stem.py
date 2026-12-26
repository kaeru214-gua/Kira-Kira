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
    for start in range(0,src.getnframes(),264600):
        left = max(0,start-22050)
        src.setpos(left)
        samples = np.frombuffer(src.readframes(start-left+286650),dtype='<i2').copy()
        x = torch.from_numpy(samples.reshape(-1,2).T).float()/32768
        y = model(x.unsqueeze(0).to(device))[0,-1].mean(0).cpu()
        y = torchaudio.functional.resample(y[start-left:start-left+264600],44100,16000)
        dst.writeframes((y.clamp(-1,1)*32767).numpy().astype('<i2').tobytes())
