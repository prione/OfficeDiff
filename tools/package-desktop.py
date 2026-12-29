"""Windows x64, Python 3.9+ and the in-box .NET Framework C# compiler. Offline build."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import zlib

os.chdir(Path(__file__).resolve().parents[1])
out = Path("bin/4.6.5")
out.mkdir(parents=True, exist_ok=True)
parser = argparse.ArgumentParser()
parser.add_argument("--refs", type=Path, help="Framework 4.8 reference assemblies for cross-builds")
parser.add_argument("--mcs", type=Path, help="Path to Mono's mcs.exe for cross-builds")
parser.add_argument("--test", action="store_true")
args = parser.parse_args()

legacy = Path("lib/OfficeDiff.Legacy.dll")
packed = out/"legacy.deflate"
compressor = zlib.compressobj(9, zlib.DEFLATED, -15)
packed.write_bytes(compressor.compress(legacy.read_bytes()) + compressor.flush())
resources = {
    packed: "legacy.deflate",
    "lib/b2xtranslator-LICENSE.txt": "legacy.txt",
    "assets/samples/変更前.xlsx": "left.xlsx",
    "assets/samples/変更後.xlsx": "right.xlsx",
}

libs = ["System", "System.Core", "System.IO.Compression", "System.Drawing",
        "System.Windows.Forms", "System.Xml", "System.Xml.Linq"]
cmd = [str(Path(os.environ.get("SystemRoot",r"C:\Windows"))/"Microsoft.NET/Framework64/v4.0.30319/csc.exe")]
if args.mcs:
    cmd = ["mono-sgen",str(args.mcs),"-langversion:5","-nostdlib","-noconfig"]
    libs.insert(0,"mscorlib")
refs = args.refs or Path()
src = sorted(Path("src").glob("*.cs"))
flags = ["-nologo","-platform:x64","-optimize+","-codepage:65001","-r:"+str(legacy)]
if args.test:
    exe = out/"Tests.exe"
    flags += ["-target:exe","-main:OfficeDiff.Tests"]
    src += sorted(Path("tests").glob("*.cs"))
    resources["tests/legacy.zip"] = "legacy.zip"
    resources["tests/art.xls.zip"] = "art.xls.zip"
else:
    exe = Path("bin/OfficeDiff-4.6.5-Windows-x64.exe")
    flags += ["-target:winexe","-main:OfficeDiff.Program","-win32icon:assets/App.ico"]
    src.remove(Path("src/Preview.cs"))
subprocess.run(cmd+flags+["-out:"+str(exe)]+["-r:"+str(refs/(lib+".dll")) for lib in libs]+
               ["-resource:"+str(file)+","+name for file,name in resources.items()]+list(map(str,src)),check=True)
print(exe,exe.stat().st_size,hashlib.sha256(exe.read_bytes()).hexdigest())
