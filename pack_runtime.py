"""Build the offline CPU runtime. Only use pinned, verified archives."""
from pathlib import Path
import hashlib,json,urllib.request,zipfile
root=Path(__file__).resolve().parent
cache=root/'kirakira.WPF/obj/pyqa'
(cache/'wheels').mkdir(parents=True,exist_ok=True)
dest=root/'kirakira.WPF/bin/Release/lib/record-runtime.zip'
dest.parent.mkdir(parents=True,exist_ok=True)
seen=set()
with zipfile.ZipFile(dest.with_suffix('.partial'),'w',zipfile.ZIP_DEFLATED,compresslevel=2) as out:
 for name,(url,sha) in json.loads((root/'runtime-lock.json').read_bytes()).items():
    archive=cache/name if name=='python.zip' else cache/'wheels'/name
    if not archive.exists():urllib.request.urlretrieve(url,archive)
    with archive.open('rb') as f:
        h=hashlib.sha256()
        for b in iter(lambda:f.read(1048576),b''):h.update(b)
    if h.hexdigest()!=sha:raise ValueError(name)
    with zipfile.ZipFile(archive) as z:
        for item in z.infolist():
            if item.is_dir():continue
            key=('' if name=='python.zip' else 'site/')+item.filename
            if key in seen or '..' in key.split('/') or ':' in key or key.startswith('/'):raise ValueError(key)
            seen.add(key)
            data=z.read(item)
            item.filename=key
            item.compress_type=zipfile.ZIP_DEFLATED
            out.writestr(item,data,compresslevel=2)
dest.with_suffix('.partial').replace(dest)
print(dest.stat().st_size)
