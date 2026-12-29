"""Rebuild the bundled BSD-licensed binary Office reader with Mono mcs (C# 7).
Run from the repository root. No downloads are needed for a normal build.
"""
import hashlib
import os
import shlex
from pathlib import Path
import subprocess
import tarfile
import tempfile
import urllib.request

commit = "3152985bdf587fe69aa88ffdfbd4ea5873831ccf"
sha256 = "a724c5e1f4812d422425851989a4a444887693b1153f14a49eb7e9c4df5e1d12"
lib = Path("lib").resolve()
lib.mkdir(exist_ok=True)
with tempfile.TemporaryDirectory(dir=".") as temp:
    archive = Path(temp) / "upstream.tar.gz"
    if os.environ.get("B2X_ARCHIVE"):
        archive = Path(os.environ["B2X_ARCHIVE"])
    else:
        urllib.request.urlretrieve("https://codeload.github.com/Sserebryan/b2xtranslator/tar.gz/" + commit, archive)
    if hashlib.sha256(archive.read_bytes()).hexdigest() != sha256:
        raise RuntimeError("Source archive checksum mismatch")
    with tarfile.open(archive) as source:
        source.extractall(temp, filter="data")
    root = Path(temp) / ("b2xtranslator-" + commit)
    (lib / "b2xtranslator-LICENSE.txt").write_text((root / "LICENSE").read_text(encoding="utf8"),encoding="utf8")

    def edit(file, start, end, replacement):
        path = root / file
        text = path.read_text(encoding="utf-8-sig")
        i = text.index(start)
        j = text.index(end,i) if end else i+len(start)
        path.write_text(text[:i]+replacement+text[j:], encoding="utf8")

    # One assembly for all readers. Include the layout XML missing from the PPT package.
    for name in ["PageSetupSequence","CustomViewSequence"]:
        edit("Xls/XlsFileFormat/ChartSequences/"+name+".cs", "namespace b2xtranslator", None,
             "using Header = b2xtranslator.Spreadsheet.XlsFileFormat.Records.Header;\nnamespace b2xtranslator")
    edit("Common/OpenXmlLib/OpenXmlPackage.cs", "public virtual void Close()", "public string FileName",
         """public System.IO.Stream Output { get; set; }
        public virtual void Close()
        {
            using (var writer = new OpenXmlWriter())
            {
                if (Output == null) writer.Open(this.FileName);
                else writer.Open(Output);
                this.WritePackage(writer);
            }
        }
        """)
    edit("Common/OpenXmlLib/OpenXmlWriter.cs", "new ZipArchive(output, ZipArchiveMode.Update)", None,
         "new ZipArchive(output, ZipArchiveMode.Create, true)")
    edit("Ppt/PresentationMLMapping/ShapeTreeMapping.cs","string path = Path.GetTempFileName();",
         "var mems = new StreamReader", "reader = ZipFactory.OpenArchive(new MemoryStream(code, false));\n                        ")
    # A .doc may end on the last table row marker (no final paragraph).
    # Do not reuse the last row's PAPX for the end-of-story sentinel.
    mapping = "Doc/WordprocessingMLMapping/DocumentMapping.cs"
    edit(mapping, "int fcRowEnd = findRowEndFc(cp, out cp, nestingLevel);", "//check all SPRMs",
         """int end = initialCp < this._doc.FIB.ccpText ? this._doc.FIB.ccpText : this._doc.Text.Count;
            while (cp < end && tai.fInTable && (nestingLevel <= 1 || tai.iTap >= nestingLevel))
            {
                int start = cp;
                int fcRowEnd = findRowEndFc(cp, out cp, nestingLevel);
                if (cp <= start) break;
                papx = findValidPapx(fcRowEnd);
                """)
    edit(mapping, "//get the next papx", "//build the grid based",
         """if (cp >= end) break;
                papx = findValidPapx(this._doc.PieceTable.FileCharacterPositions[cp]);
                tai = new TableInfo(papx);
            }

            """)
    for loop in ("while (tai.iTap == nestingLevel)", "while (tai.fInTable)"):
        edit(mapping, loop, None, "int end = initialCp < this._doc.FIB.ccpText ? this._doc.FIB.ccpText : this._doc.Text.Count;\n                " +
             loop.replace("while (", "while (cp < end && "))
    args = shlex.split(os.environ.get("MCS", "mcs")) + ["-langversion:latest","-target:library","-optimize+","-codepage:utf8","-platform:x64",
            "-r:System.Xml.Linq.dll","-r:System.Drawing.dll","-r:System.IO.Compression.dll","-r:System.Core.dll",
            "-out:"+str(lib/"OfficeDiff.Legacy.dll")]
    args += [str(p.relative_to(root)) for d in ("Common","Doc","Ppt","Xls") for p in sorted((root / d).rglob("*.cs"))]
    for p in sorted((root/"Ppt/PresentationMLMapping/Defaults").rglob("*.xml")):
        args.append("-resource:"+str(p.relative_to(root))+",b2xtranslator."+".".join(p.relative_to(root/"Ppt").parts))
    raise SystemExit(subprocess.run(args, cwd=root).returncode)
