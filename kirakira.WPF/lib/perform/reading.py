"""Local reading keys for matching only. Never changes the displayed text."""
import sys, json, re, unicodedata as ud
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'reading_deps'))
import pykakasi
k=pykakasi.kakasi()
def kana(text):
    parts=k.convert(ud.normalize('NFKC',text))
    return re.sub(r'[^\w]','',''.join(p['hira'] for p in parts)).lower()
if __name__=='__main__':
    convert=(lambda x:" ".join(p["hepburn"] for p in k.convert(x.replace("愛して","あいして"))).strip()) if "--romaji" in sys.argv else kana
    json.dump([convert(x) for x in json.loads(sys.stdin.buffer.read().decode('utf-8-sig'))],sys.stdout,ensure_ascii=True)
