import os,sys,subprocess,time,signal
from pathlib import Path as P
from tempfile import TemporaryDirectory
v=sys.argv[1]
exe="run/OfficeDiff-"+v+"-Windows-x64.exe"
with TemporaryDirectory(dir=P.cwd()) as folder:
    tmp=P(folder)
    env=dict(os.environ,TMPDIR=folder,TEMP=folder,TMP=folder)
    proc=subprocess.Popen(['mono-sgen',exe,'large/dense-0.xlsx','large/dense-1.xlsx'],env=env)
    try:
        for i in range(900):
            if proc.poll()!=None:raise Exception("early exit")
            files=[]
            for fd in P('/proc',str(proc.pid),'fd').glob('*'):
                try:
                    target=os.readlink(fd)
                    if target.startswith(str(tmp)+'/OfficeDiff-') and fd.stat().st_size>524288:
                        files.append(fd.stat().st_size)
                except FileNotFoundError:pass
            if files:break
            time.sleep(.05)
        assert files,'temp write did not start'
    finally:
        proc.kill()
        proc.wait(8)
    rem=list(tmp.glob("OfficeDiff-*"))
    print('forced termination',v,'open temp bytes',sum(files),'remaining files',len(rem),'remaining bytes',sum(f.stat().st_size for f in rem),flush=True)
    assert not rem
