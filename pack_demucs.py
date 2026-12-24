"""Prepare a compact Demucs checkpoint without changing any loaded weight."""
import sys
from pathlib import Path
import torch

src, dst = map(Path, sys.argv[1:])
if src.resolve() == dst.resolve():
    raise ValueError("Use a separate staging directory")
torch.set_num_threads(3)
weights = torch.load(src, map_location="cpu", weights_only=True)
packed = weights.copy()
if hasattr(weights, "_metadata"):
    packed._metadata = weights._metadata
for name, value in weights.items():
    if value.dtype == torch.float32:
        half = value.half()
        if torch.equal(value.view(torch.int32), half.float().view(torch.int32)):
            packed[name] = half
torch.save(packed, dst)
loaded = torch.load(dst, map_location="cpu", weights_only=True)
if loaded.keys() != weights.keys():
    raise RuntimeError("Missing weights")
for name, value in weights.items():
    check = loaded[name].to(value.dtype)
    if not torch.equal(check.reshape(-1).view(torch.uint8), value.reshape(-1).view(torch.uint8)):
        raise RuntimeError(name)
print("Verified tensors:", len(loaded), "bytes:", dst.stat().st_size)
