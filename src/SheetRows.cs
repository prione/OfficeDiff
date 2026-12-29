using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // Excel parts are streamed, never loaded as a single DOM. Keep a separate
        // budget so navigating back does not charge the ZIP entry a second time.
        const long LargePart = 1024L << 20;
        long sheetBudget = 4L << 30;
        readonly List<SheetRows> rowStores = new List<SheetRows>();

        ZipArchiveEntry SheetEntry(string path)
        {
            var part = zip.GetEntry(path);
            if (part == null || part.Length > LargePart || (sheetBudget -= part.Length) < 0)
                throw new InvalidDataException("シートの展開サイズが上限を超えています。");
            return part;
        }

        static XmlReader StreamXml(Stream input)
        {
            return XmlReader.Create(input,new XmlReaderSettings {
                CloseInput=true, XmlResolver=null, DtdProcessing=DtdProcessing.Prohibit,
                MaxCharactersInDocument=LargePart, IgnoreComments=true
            });
        }

        static Stream Scratch(long length)
        {
            if (length <= 2L << 20) return new MemoryStream();
            return TempFile();
        }

        internal static Stream TempFile()
        {
            string path = Path.Combine(Path.GetTempPath(),"OfficeDiff-"+Guid.NewGuid().ToString("N")+".tmp");
            // Windows removes a delete-on-close file when the process dies.
            // Mono implements deletion in Dispose. Unlink our private file on
            // Unix before writing any document data, including on forced exit.
            bool unix=Environment.OSVersion.Platform==PlatformID.Unix;
            var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,
                FileOptions.RandomAccess | (unix ? FileOptions.None : FileOptions.DeleteOnClose));
            if (unix)
            {
                try { File.Delete(path); }
                catch { file.Dispose();throw; }
            }
            return file;
        }

        // A window over the shared seekable store. Only the session worker uses it.
        sealed class Window : Stream
        {
            readonly Stream source;
            long left;
            public Window(Stream input,long start,long length)
            {
                source=input;
                source.Position=start;
                left=length;
            }
            public override int Read(byte[] bytes,int offset,int count)
            {
                if (left==0) return 0;
                int n=source.Read(bytes,offset,(int)Math.Min(left,count));
                left-=n;
                return n;
            }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override void Flush() {}
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long n,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long n) { throw new NotSupportedException(); }
            public override void Write(byte[] b,int p,int n) { throw new NotSupportedException(); }
        }

        // Store the original UTF-8 once and index the start of every row. Missing
        // rows share the next offset. Parsing cells remains XmlReader's job.
        internal sealed class SheetRows : IDisposable
        {
            const int Block = 128*1024;
            readonly Package owner;
            readonly ZipArchiveEntry entry;
            readonly List<int> offsets = new List<int>();
            readonly XmlNamespaceManager ns = new XmlNamespaceManager(new NameTable());
            Stream input,cache;
            byte[] buffer, slice;
            int count,position, loadedRow=-1, length, written;
            bool inside,done,slow,measure;
            public int LastCol,LastRow;
            public HashSet<int> Sparse;
            public bool HasDimension;
            public float RowHeight;
            public bool Complete { get { return done; } }
            public bool Large { get { return entry.Length>2L<<20; } }

            public SheetRows(Package package,string path)
            {
                owner=package;
                entry=owner.SheetEntry(path);
                using (var r=StreamXml(entry.Open()))
                    while (r.Read())
                    {
                        owner.stop.ThrowIfCancellationRequested();
                        if (r.NodeType!=XmlNodeType.Element) continue;
                        if (r.LocalName=="sheetFormatPr")
                            Single.TryParse(r["defaultRowHeight"],System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,out RowHeight);
                        if (r.LocalName=="dimension" && r["ref"]!=null)
                        {
                            string reference=r["ref"];
                            var last=Address(reference.Substring(reference.LastIndexOf(':')+1));
                            if (last.X>=0 && last.Y>=0)
                            {
                                LastCol=last.X; LastRow=last.Y; HasDimension=true;
                            }
                        }
                        if (r.LocalName!="sheetData") continue;
                        if (r.IsEmptyElement) { done=true; break; }
                        slow=r.Prefix.Length!=0;
                        foreach (var item in ((IXmlNamespaceResolver)r).GetNamespacesInScope(XmlNamespaceScope.ExcludeXml))
                            ns.AddNamespace(item.Key,item.Value);
                        break;
                    }
            }

            public void Measure(bool preview)
            {
                if (!measure && offsets.Count!=0)
                {
                    // A drawing discovered late can turn a dense range into a
                    // sparse one. Re-index the preview rows including addresses.
                    Dispose();
                    cache=input=null;fallback=null;offsets.Clear();
                    loadedRow=-1;position=count=0;inside=done=false;
                }
                measure=true;
                if (Sparse==null) Sparse=new HashSet<int>();
                Ensure(preview && Large ? Rows : 1048576);
            }

            void Include(int col,int row)
            {
                if (col<0 || row<0 || col>16383 || row>1048575) throw new InvalidDataException("セル番地が範囲外です。");
                LastCol=Math.Max(LastCol,col);
                LastRow=Math.Max(LastRow,row);
                if (Sparse!=null)
                {
                    Sparse.Add(TileKey(col,row));
                    if (Sparse.Count>100000) throw new NotSupportedException("データを含む表示範囲が多すぎます。");
                }
            }

            void StartRow(int number,int at)
            {
                if (number<=offsets.Count || number>1048576)
                    throw new InvalidDataException("行番号が不正です。");
                while (offsets.Count<number) offsets.Add(at);
            }

            void Finish(int end)
            {
                offsets.Add(end);
                done=true;
                if (input!=null) input.Dispose();
                input=null;
                buffer=null;
            }

            // The common case has unprefixed UTF-8 tags with explicit addresses.
            // Any unusual syntax goes through a full streaming XML reader instead
            // of guessing tag boundaries inside comments, CDATA or a namespace.
            static bool Tag(byte[] b,int p,string tag)
            {
                for (int k=0;k<tag.Length;k++) if (b[p+k]!=tag[k]) return false;
                byte c=b[p+tag.Length];
                return c==' ' || c=='>' || c=='/' || c=='\t' || c=='\n' || c=='\r';
            }

            bool RowNumber(byte[] b,int p,int offset)
            {
                if (b[p++]!=' ' || b[p++]!='r' || b[p++]!='=' || b[p++]!='"') return false;
                int row=0;
                while (b[p]>='0' && b[p]<='9' && row<=1048576) row=row*10+b[p++]-'0';
                if (b[p]!='"') return false;
                StartRow(row,offset);
                return true;
            }

            // For ordinary UTF-8 cell blocks only row boundaries matter. 'w'
            // in <row is rare in cell data. Exclude sheetData boundaries,
            // namespace prefixes, comments and processing instructions first.
            // More() provides 32 lookahead bytes, including at the block seam.
            bool RowBlock(byte[] b,int end,int origin)
            {
                var pin=GCHandle.Alloc(b,GCHandleType.Pinned);
                try
                {
                    IntPtr bytes=pin.AddrOfPinnedObject();
                    int pos=3;
                    while (pos<end+3)
                    {
                        int delta=ByteBlocks.IndexOf(IntPtr.Add(bytes,pos),(byte)'w',end+3-pos);
                        if (delta<0) break;
                        int w=pos+delta;
                        if (b[w-3]=='<' && b[w-2]=='r' && b[w-1]=='o' && Tag(b,w-2,"row") &&
                            !RowNumber(b,w+1,origin+w-3)) return false;
                        pos=w+1;
                    }
                    return true;
                }
                finally { pin.Free(); }
            }

            bool Scan(int start,int end,int origin)
            {
                byte[] b=buffer;
                if (start==0 && inside && !measure && end>256 && !ByteBlocks.Contains(b,(byte)'h',end+12) &&
                    !ByteBlocks.Contains(b,(byte)':',end+12) && !ByteBlocks.Contains(b,(byte)'!',end+12) &&
                    !ByteBlocks.Contains(b,(byte)'?',end+12)) return RowBlock(b,end,origin);
                for (int i=start;i<end;i++)
                {
                    if (b[i]!='<') continue;
                    int p=i+1;
                    byte c=b[p];
                    if (c=='!' || (c=='?' && origin+i>3)) return false;
                    if (!inside)
                    {
                        if (c=='s' && Tag(b,p,"sheetData")) inside=true;
                        continue;
                    }
                    if (c=='/' && b[p+1]!='s')
                    {
                        if (b[p+1]=='v' && b[p+2]=='>' && b[p+3]=='<' && b[p+4]=='/' && b[p+5]=='c' && b[p+6]=='>') i+=7;
                        continue;
                    }
                    if (c=='/' && Tag(b,p+1,"sheetData"))
                    {
                        Finish(origin+i);
                        return true;
                    }
                    if (((c=='c' && !measure) || c=='v') && b[p+1]!=':') continue;
                    if (c=='r' && Tag(b,p,"row"))
                    {
                        if (!RowNumber(b,p+3,origin+i)) return false;
                    }
                    else if (measure && c=='c' && Tag(b,p,"c"))
                    {
                        p++;
                        if (b[p++]!=' ' || b[p++]!='r' || b[p++]!='=' || b[p++]!='"') return false;
                        int col=0;
                        while (b[p]>='A' && b[p]<='Z' && col<=16384) col=26*col+b[p++]-'A'+1;
                        if (col==0 || b[p]<'0' || b[p]>'9') return false;
                        Include(col-1,offsets.Count-1);
                    }
                    else if (c!='/' && c!='c' && c!='v' && c!='f' && c!='t' && c!='i' && c!='r')
                        return false;
                    else if (b[p+1]==':') return false;
                }
                return true;
            }

            // Look ahead 32 bytes so a row address crossing a block is indexed once.
            void More()
            {
                if (input==null)
                {
                    input=entry.Open();
                    buffer=new byte[Block+64];
                    cache=Scratch(entry.Length);
                    written=0;
                }
                int keep=count-position;
                if (keep!=0) Buffer.BlockCopy(buffer,position,buffer,0,keep);
                int n=input.Read(buffer,keep,Block);
                if (written+n>LargePart) throw new InvalidDataException("シートが大きすぎます。");
                if (written==0 && (n<4 || buffer[0]==255 || buffer[0]==254 || buffer[1]==0))
                { slow=true; return; }
                int origin=written-keep;
                // During sequential indexing the stream already points to the
                // append position. Only a foreground read requires a seek.
                if (cache.Position!=written) cache.Position=written;
                cache.Write(buffer,keep,n);
                written+=n;
                count=keep+n;
                position=n==0 ? count : Math.Max(0,count-32);
                if (n==0) Array.Clear(buffer,count,32);
                if (!Scan(0,position,origin) || (!done && n==0)) slow=true;
            }

            // Compatibility path for UTF-16, implicit row numbers, XML comments,
            // extra namespace prefixes and nonstandard attribute ordering.
            XmlReader fallback;
            int sheetDepth;
            void ReadRows(int end)
            {
                if (fallback==null)
                {
                    if (input!=null) input.Dispose();
                    input=null;
                    buffer=null;
                    if (cache!=null) cache.Dispose();
                    cache=Scratch(entry.Length);
                    offsets.Clear();
                    loadedRow=-1;
                    if (Sparse!=null) Sparse.Clear();
                    fallback=StreamXml(entry.Open());
                    while (fallback.Read() && !(fallback.NodeType==XmlNodeType.Element && fallback.LocalName=="sheetData"))
                        owner.stop.ThrowIfCancellationRequested();
                    sheetDepth=fallback.Depth;
                    if (!fallback.EOF && !fallback.IsEmptyElement) fallback.Read();
                }
                var r=fallback;
                cache.Position=cache.Length;
                while (!r.EOF && r.Depth>sheetDepth)
                {
                    owner.stop.ThrowIfCancellationRequested();
                    if (offsets.Count>end) return;
                    if (r.NodeType!=XmlNodeType.Element || r.LocalName!="row") { r.Read(); continue; }
                    int row=r["r"]==null ? offsets.Count+1 : Int32.Parse(r["r"]);
                    StartRow(row,(int)cache.Position);
                    using (var part=r.ReadSubtree())
                    using (var writer=XmlWriter.Create(cache,new XmlWriterSettings {
                        Encoding=new UTF8Encoding(false),OmitXmlDeclaration=true,CloseOutput=false }))
                    {
                        int col=-1;
                        while (part.Read())
                        {
                            if (part.NodeType==XmlNodeType.Element)
                            {
                                if (part.LocalName=="c")
                                {
                                    owner.stop.ThrowIfCancellationRequested();
                                    col=part["r"]==null ? col+1 : Address(part["r"]).X;
                                    if (measure) Include(col,row-1);
                                }
                                writer.WriteStartElement(part.Prefix,part.LocalName,part.NamespaceURI);
                                writer.WriteAttributes(part,true);
                                if (part.IsEmptyElement) writer.WriteEndElement();
                            }
                            else if (part.NodeType==XmlNodeType.EndElement) writer.WriteEndElement();
                            else if (part.HasValue && part.NodeType!=XmlNodeType.ProcessingInstruction)
                                writer.WriteString(part.Value);
                            if (cache.Position>LargePart) throw new InvalidDataException("シートが大きすぎます。");
                        }
                    }
                    r.Read();
                }
                fallback.Dispose();
                fallback=null;
                Finish((int)cache.Position);
            }

            public bool Distant(int row) { return !done && Large && row>offsets.Count+512; }

            public void Prepare(int row,CancellationToken token)
            {
                owner.stop=token;
                Ensure(row+Rows);
            }

            void Ensure(int end)
            {
                while (!done && ((slow && fallback==null) || offsets.Count<=end))
                {
                    owner.stop.ThrowIfCancellationRequested();
                    if (!slow) { More(); continue; }
                    try { ReadRows(end); }
                    catch
                    {
                        if (fallback!=null) fallback.Dispose();
                        fallback=null;
                        throw;
                    }
                }
            }

            int Offset(int row) { return offsets.Count==0 ? 0 : offsets[Math.Min(row,offsets.Count-1)]; }

            // A small reusable read window covers common 32-row stripes. Very wide
            // stripes go directly through the limited stream instead of a big array.
            void Load(int row)
            {
                if (loadedRow==row) return;
                Ensure(row+Rows);
                int start=Offset(row);
                length=Offset(row+Rows)-start;
                if (length>0 && length<=1024*1024)
                {
                    if (slice==null || slice.Length<length) slice=new byte[Math.Min(1024*1024,Math.Max(4096,length*2))];
                    if (cache.Position!=start) cache.Position=start;
                    for (int pos=0;pos<length;)
                    {
                        int n=cache.Read(slice,pos,length-pos);
                        if (n==0) throw new EndOfStreamException();
                        pos+=n;
                    }
                }
                loadedRow=row;
            }

            public XmlReader Range(int col,int row)
            {
                Load(row);
                Stream stream=length==0 ? Stream.Null : length<=1024*1024 ?
                    (Stream)new MemoryStream(slice,0,length,false) : new Window(cache,Offset(row),length);
                var context=new XmlParserContext(ns.NameTable,ns,null,XmlSpace.None,Encoding.UTF8);
                return XmlReader.Create(stream,new XmlReaderSettings {
                    CloseInput=true,ConformanceLevel=ConformanceLevel.Fragment,XmlResolver=null,
                    DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=LargePart
                },context);
            }

            public bool EqualRows(SheetRows other,int row,bool sharedStrings)
            {
                Load(row);
                other.Load(row);
                if (length!=other.length || length>1024*1024) return false;
                if (!ByteBlocks.Same(slice,other.slice,length)) return false;
                // Identical XML can still reference different strings. Parse
                // those references once, without constructing two sets of cells.
                if (sharedStrings && ByteBlocks.Contains(slice,(byte)'t',length))
                    using (var r=Range(0,row))
                    {
                        bool shared=false;
                        while (r.Read())
                        {
                            if (r.NodeType!=XmlNodeType.Element) continue;
                            if (r.LocalName=="c") shared=r["t"]=="s";
                            else if (shared && r.LocalName=="v")
                            {
                                owner.stop.ThrowIfCancellationRequested();
                                string value=r.ReadString();
                                int id;
                                if (!Int32.TryParse(value,out id) || owner.SharedAt(id)!=other.owner.SharedAt(id))
                                    return false;
                            }
                        }
                    }
                return true;
            }

            public void Dispose()
            {
                if (fallback!=null) fallback.Dispose();
                if (input!=null) input.Dispose();
                if (cache!=null) cache.Dispose();
            }
        }
    }
}
