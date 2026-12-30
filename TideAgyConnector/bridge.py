"""Foreground child of Antigravity's own WSL sidecar manager, never a daemon."""
import base64
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import uuid

HERE = Path(__file__).absolute().parent
HOME = Path.home()
API = HOME / ".gemini/antigravity/bin/agentapi"
def safe_file(f, own=True):
    try:
        s = f.lstat()
        return (f.is_absolute() and f.resolve(strict=True)==f and stat.S_ISREG(s.st_mode)
                and (not own or (s.st_uid == os.getuid() and s.st_nlink == 1 and not s.st_mode & 0o022)))
    except (OSError, RuntimeError):
        return False

def runtime():
    # Only use the same bundled language_server as the App's installed shim.
    if not safe_file(API) or API.stat().st_size>1024:
        return None
    shim = API.read_text()
    match = re.fullmatch(r'#!/bin/sh\nexec "([^"\n]+)" agentapi "\$@"\n?',shim)
    if not match:
        return None
    exe=Path(match[1])
    if (exe.parent.parent != HOME/".antigravity-server/bin" or exe.name!="language_server"
        or not re.fullmatch(r'[a-zA-Z0-9_.-]+',exe.parent.name) or not safe_file(exe) or not os.access(exe,os.X_OK)):
        return None
    return exe

def object_line(obj):
    result=json.dumps(obj,ensure_ascii=False,separators=(',',':')).encode('utf-8')
    return base64.b64encode(result) if len(result)<=3000000 else b'unavailable'

def serve(line, source, scope):
    if line == "probe":
        return b'ready' if runtime() else b'unavailable'
    if line == "stats":
        return ('ready:'+str(len(source.index())) if runtime() else 'unavailable').encode('ascii')
    if line == "index":
        return object_line({'scope':scope,'items':source.index()})
    fields=line.split('|')
    if len(fields)<3 or fields[1]!=scope:
        return b'stale'
    op,_,ident=fields[:3]
    if not re.fullmatch('[0-9a-f-]{36}',ident) or str(uuid.UUID(ident))!=ident or uuid.UUID(ident).int==0:
        return b'stale'
    if not ((op in ("version","read","choice") and len(fields)==3) or
            (op=="v1" and len(fields)==5) or (op=="v2" and len(fields)==6)):
        return b'unsupported'
    snap=source.read(ident)
    if not snap or snap["id"]!=ident:
        return b'stale'
    if op=="read":
        return object_line(snap)
    if op=="version":
        return str(snap["version"]).encode("ascii")
    if op=="choice":
        # Only disclose the model id of a validated, complete turn.  Never
        # expose settings, metadata or private model output to the handset.
        raw, ver = source._snapshot(ident)
        if ver != snap["version"]:
            return b"stale"
        row = json.loads(raw.rstrip("\n").rsplit("\n",1)[-1])
        model = row.get("model","")
        if (row.get("source")!="MODEL" or row.get("type")!="PLANNER_RESPONSE"
                or row.get("status")!="DONE" or not isinstance(model,str)
                or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._/+:-]{0,126}",model)):
            return b"selected:"
        return b"selected:"+model.encode("ascii")
    options=[]
    if op=="v2":
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._/+:-]{0,126}",fields[5]) or ".." in fields[5] or "://" in fields[5]:
            return b"unsupported"
        options=["--model="+fields[5]]
    if str(snap["version"])!=fields[3]:
        return b'stale'
    prompt=base64.b64decode(fields[4],validate=True).decode("utf-8")
    if not prompt.strip() or len(prompt)>14000 or "\0" in prompt or prompt.lstrip().startswith('-'):
        return b'unsupported'
    exe=runtime()
    if not exe:
        return b'unavailable'
    fresh=source.read(ident)
    if fresh!=snap:
        return b'stale'
    try:
        answer=subprocess.run([str(exe),"agentapi","send-message","--as-user",*options,ident,prompt],
            stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=29,check=False)
    except (OSError,subprocess.SubprocessError):
        return b'unknown'
    return b'accepted' if answer.returncode==0 else b'unknown'

def main():
    if HERE != HOME/".gemini/config/sidecars/tide-link" or HERE.stat().st_uid!=os.getuid() or HERE.stat().st_mode&0o077:
        return 2
    for file in ("bridge.py","records.py","binding.json"):
        if not safe_file(HERE/file):
            return 3
    opts=json.loads((HERE/"binding.json").read_bytes())
    scope=opts["scope"]
    relay=Path(opts["relay"])
    if (not re.fullmatch('[a-f0-9]{32}',scope) or not safe_file(relay,False)
        or relay.parts[-4:]!=("TideWake","Connectors","Antigravity","TideWslRelay.exe")
        or relay.stat().st_size>512*1024 or hashlib.sha256(relay.read_bytes()).hexdigest()!=opts["sha256"]):
        print("Tide WSL: relay rejected",flush=True)
        return 4
    spec=importlib.util.spec_from_file_location("records", HERE/"records.py")
    source=importlib.util.module_from_spec(spec)
    sys.modules['records']=source
    spec.loader.exec_module(source)
    print("Tide WSL: "+("runtime ready" if runtime() else "runtime unavailable"),flush=True)
    with subprocess.Popen([str(relay)],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
                          close_fds=True) as child:
        while True:
            raw=child.stdout.readline(65542)
            if not raw:
                break
            if not raw.endswith(b'\n') or len(raw)>65541:
                return 5
            try:
                result=serve(raw[:-1].decode('ascii'),source,scope)
            except Exception:
                result=b'unknown'
            child.stdin.write(result+b'\n')
            child.stdin.flush()
        return child.wait()

if __name__=="__main__":
    try:
        sys.exit(main())
    except Exception:
        print("Tide WSL: local relay unavailable",flush=True)
        sys.exit(6)
