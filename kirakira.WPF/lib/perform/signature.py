"""Compute a Shazam signature locally from up to 12 seconds of mono PCM."""
import asyncio, io, json, sys, wave
from shazamio_core import Recognizer, SearchParams

async def main():
    pcm = sys.stdin.buffer.read(384001)
    if not 383360 <= len(pcm) <= 384000 or len(pcm) % 2:
        raise ValueError("expected 12 s of PCM")
    buf = io.BytesIO()
    with wave.open(buf, "wb") as w:
        w.setparams((1, 2, 16000, 0, "NONE", "NONE"))
        w.writeframes(pcm)
    r = await Recognizer(12).recognize_bytes(buf.getvalue(), SearchParams(12))
    print(json.dumps(dict(timezone=r.timezone, timestamp=r.timestamp,
                          signature=dict(uri=r.signature.uri, samplems=r.signature.samples))))

if __name__ == "__main__":
    asyncio.run(main())
