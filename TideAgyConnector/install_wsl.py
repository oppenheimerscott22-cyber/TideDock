"""Install into the current WSL user's Antigravity App profile only."""
from pathlib import Path
import argparse
import stat
import os
import sys
import hashlib
import json
import runpy
import tempfile
import time
import uuid

SOURCE = Path(__file__).absolute().parent
ROOT = Path.home()/".gemini/config"
TARGET = ROOT/"sidecars/tide-link"

def require(ok,reason):
    if not ok:
        raise ValueError(reason)

def checked(path,is_dir=False):
    s=path.lstat()
    require(path.resolve(strict=True)==path and s.st_uid==os.getuid() and not s.st_mode&0o022,"unsafe-path")
    require(stat.S_ISDIR(s.st_mode) if is_dir else stat.S_ISREG(s.st_mode) and s.st_nlink==1 and s.st_size<8*1024*1024,"unsafe-type")

def dump(value):
    return (json.dumps(value,ensure_ascii=False,indent=2)+"\n").encode("utf-8")

def unique(pairs):
    result=dict(pairs)
    require(len(result)==len(pairs),"ambiguous-json")
    return result

def exclusive(path,content):
    with path.open("xb") as f:
        f.write(content)
        f.flush()
        os.fsync(f.fileno())

def install(relay,enable=False,check=False):
    os.umask(0o077)
    require(os.getuid()!=0,"use-normal-wsl-user")
    checked(Path.home()/".gemini",True)
    if os.path.lexists(ROOT):
        checked(ROOT,True)
    conf=ROOT/"config.json"
    exists=os.path.lexists(conf)
    if exists:
        checked(conf)
    raw=conf.read_bytes() if exists else b'{}'
    prefs=json.loads(raw,object_pairs_hook=unique)
    sidecars=prefs.setdefault("sidecars",{})
    require(isinstance(sidecars,dict),"invalid-config")
    if os.path.lexists(TARGET.parent):
        checked(TARGET.parent,True)
    bridge=runpy.run_path(str(SOURCE/"bridge.py"))
    require(bridge["runtime"]() is not None,"no-supported-agentapi")
    require(os.environ.get("WSL_INTEROP") and os.access("/usr/bin/python3",os.X_OK),"no-interop")
    require(relay.is_absolute() and relay.parts[-4:]==("TideWake","Connectors","Antigravity","TideWslRelay.exe"),"invalid-relay")
    if check:
        print('{"prerequisites":true,"writes":0}')
        return
    require(bridge["safe_file"](relay,False) and 0<relay.stat().st_size<=524288,"invalid-relay")
    files={name:(SOURCE/name).read_bytes() for name in ("records.py","bridge.py")}
    for name,data in files.items():
        compile(data,name,"exec")
    present=os.path.lexists(TARGET)
    if present:
        checked(TARGET,True)
        checked(TARGET/"binding.json")
        scope=json.loads((TARGET/"binding.json").read_bytes())["scope"]
        require(uuid.UUID(hex=scope).hex==scope,"invalid-installation")
    else:
        require("tide-link" not in sidecars,"foreign-config")
        scope=uuid.uuid4().hex
    files["binding.json"]=dump({"scope":scope,"relay":str(relay),"sha256":hashlib.sha256(relay.read_bytes()).hexdigest()})
    files["sidecar.json"]=dump({"display_name":"潮汐互联 · 桌面续聊","description":"仅连接本机潮汐宿主，沿用原会话。无额外项目授权。",
        "command":"/usr/bin/python3","args":["-I","-B",str(TARGET/"bridge.py")],"restart_policy":"on-failure"})
    if present:
        for name,data in files.items():
            checked(TARGET/name)
            require((TARGET/name).read_bytes()==data,"different-installation")
    if enable and exists and sidecars.get("tide-link",{}).get("enabled") is not True:
        backup=ROOT/("config.before-tide-"+time.strftime("%Y%m%d-%H%M%S")+".bak")
        exclusive(backup,raw)
        require(backup.read_bytes()==raw,"backup-mismatch")
    if not present:
        ROOT.mkdir(mode=0o700,exist_ok=True)
        checked(ROOT,True)
        TARGET.parent.mkdir(mode=0o700,exist_ok=True)
        checked(TARGET.parent,True)
        TARGET.mkdir(mode=0o700)
        for name,data in files.items():
            exclusive(TARGET/name,data)
            require((TARGET/name).read_bytes()==data,"component-mismatch")
    if enable:
        entry=sidecars.setdefault("tide-link",{})
        if entry.get("enabled") is not True:
            entry["enabled"]=True
            final=dump(prefs)
            with tempfile.NamedTemporaryFile(dir=ROOT,prefix=".tide-",delete=False) as tmp:
                tmp.write(final)
                tmp.flush()
                os.fsync(tmp.fileno())
            pending=Path(tmp.name)
            try:
                require((exists and conf.read_bytes()==raw) or (not exists and not os.path.lexists(conf)),"config-changed")
                os.replace(pending,conf)
                require(json.loads(conf.read_bytes())==prefs,"config-check")
            finally:
                pending.unlink(missing_ok=True)
    print(json.dumps(dict(installed=True,verified=True,enabled=sidecars.get('tide-link',{}).get('enabled',False),existing=present)))

if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--relay",type=Path,required=True)
    mode=parser.add_mutually_exclusive_group()
    mode.add_argument("--enable",action="store_true")
    mode.add_argument("--check",action="store_true")
    args=parser.parse_args()
    try:
        install(args.relay,args.enable,args.check)
    except Exception as exc:
        print("Tide WSL: "+(str(exc) if type(exc) is ValueError and str(exc).replace("-","").isalpha() else type(exc).__name__),file=sys.stderr)
        sys.exit(1)
