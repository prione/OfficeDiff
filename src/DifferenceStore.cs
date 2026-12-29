using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    // UI-thread owned. Keep one index entry per changed page, not one per
    // change. The list, F3 and background results share this store.
    sealed class DifferenceStore : IDisposable
    {
        const int CacheRows=4096;
        sealed class Block
        {
            public int Page,Size,First,Visible;
            public long Offset=-1;
            public List<Difference> Rows;
            public BitArray Matches;

            public void Filter(string needle,List<Difference> rows)
            {
                Matches=null;
                Visible=Size;
                if (needle.Length==0) return;
                Visible=0;
                for (int i=0;i<Size;i++)
                    if (rows[i].Matches(needle))
                    {
                        if (Matches==null) Matches=new BitArray(Size);
                        Matches[i]=true;
                        Visible++;
                    }
                if (Visible==Size) Matches=null;
            }
        }

        readonly List<Block> blocks=new List<Block>();
        readonly Queue<Block> cache=new Queue<Block>();
        Stream file;
        readonly object fileGate=new object();
        int generation;
        string filter="";
        public int Total { get; private set; }
        public int Count { get; private set; }
        internal int Cached { get; private set; }

        void Spill(Block b)
        {
            if (b.Offset>=0) return;
            if (file==null) file=Package.TempFile();
            long offset=file.Seek(0,SeekOrigin.End);
            using (var output=new BinaryWriter(file,Encoding.UTF8,true))
                foreach (var d in b.Rows)
                {
                    output.Write((byte)d.Type);output.Write(d.Structure);output.Write(d.Left);output.Write(d.Right);
                    output.Write(d.Area.X);output.Write(d.Area.Y);output.Write(d.Area.Width);output.Write(d.Area.Height);
                    output.Write(d.Location);output.Write(d.Detail);
                }
            b.Offset=offset;
        }

        void Cache(Block b,List<Difference> rows)
        {
            lock (fileGate) CacheCore(b,rows);
        }

        void CacheCore(Block b,List<Difference> rows)
        {
            // Keep a single oversized page intact. Never evict its rows halfway
            // through a paint, or rewrite a block when revisiting the same page.
            while (cache.Count!=0 && Cached+b.Size>CacheRows)
            {
                var old=cache.Peek();
                Spill(old);
                cache.Dequeue();
                old.Rows=null;
                Cached-=old.Size;
            }
            b.Rows=rows;
            cache.Enqueue(b);
            Cached+=b.Size;
        }

        List<Difference> Read(Block b,bool retain=true)
        {
            lock (fileGate) return ReadCore(b,retain);
        }

        List<Difference> ReadCore(Block b,bool retain)
        {
            if (b.Rows!=null) return b.Rows;
            file.Position=b.Offset;
            var rows=new List<Difference>(b.Size);
            using (var input=new BinaryReader(file,Encoding.UTF8,true))
                for (int i=0;i<b.Size;i++)
                    rows.Add(new Difference {
                        Page=b.Page,Type=input.ReadByte(),Structure=input.ReadBoolean(),Left=input.ReadInt32(),Right=input.ReadInt32(),
                        Area=new RectangleF(input.ReadSingle(),input.ReadSingle(),input.ReadSingle(),input.ReadSingle()),
                        Location=input.ReadString(),Detail=input.ReadString()
                    });
            // Reading an existing result must not depend on having enough
            // space to evict another block. Cache insertion is optional here.
            if (retain)
            {
                try { CacheCore(b,rows); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return rows;
        }

        // Jumps can discover later pages before the scanner reaches them.
        int LowerBound(int page)
        {
            int lo=0,hi=blocks.Count;
            while (lo<hi)
            {
                int mid=(lo+hi)/2;
                if (blocks[mid].Page<page) lo=mid+1;
                else hi=mid;
            }
            return lo;
        }

        // Never cause disk I/O solely because a scroll crosses a boundary.
        internal List<Difference> InMemory(int page)
        {
            int at=LowerBound(page);
            return at<blocks.Count && blocks[at].Page==page ? blocks[at].Rows : null;
        }

        public void Add(int page,List<Difference> rows)
        {
            if (rows.Count==0) return;
            int at=LowerBound(page);
            if (at<blocks.Count && blocks[at].Page==page) return;
            var b=new Block { Page=page,Size=rows.Count,First=at<blocks.Count ? blocks[at].First : Count };
            b.Filter(filter,rows);
            Cache(b,rows);
            blocks.Insert(at,b);
            for (int i=at+1;i<blocks.Count;i++) blocks[i].First+=b.Visible;
            Total+=b.Size;
            Count+=b.Visible;
        }

        // The UI owns the ordered index. Compute masks on a worker and
        // publish them together, including pages appended during the search.
        public async Task FilterAsync(string needle,CancellationToken token)
        {
            if (filter==needle) return;
            if (needle.Length==0 || Total<=CacheRows) { Filter(needle);return; }
            int version=generation;
            var masks=new Dictionary<Block,Block>();
            while (masks.Count<blocks.Count)
            {
                var pending=blocks.FindAll(b=>!masks.ContainsKey(b));
                await Task.Run(()=>{
                    foreach (var b in pending)
                    {
                        token.ThrowIfCancellationRequested();
                        List<Difference> rows;
                        lock (fileGate)
                        {
                            if (generation!=version) throw new OperationCanceledException();
                            rows=ReadCore(b,false);
                        }
                        var mask=new Block { Size=b.Size };
                        mask.Filter(needle,rows);
                        masks.Add(b,mask);
                    }
                },token);
                token.ThrowIfCancellationRequested();
                if (generation!=version) throw new OperationCanceledException();
            }
            Count=0;
            foreach (var b in blocks)
            {
                var mask=masks[b];
                b.First=Count;b.Visible=mask.Visible;b.Matches=mask.Matches;
                Count+=b.Visible;
            }
            filter=needle;
        }

        public void Filter(string needle)
        {
            if (filter==needle) return;
            filter=needle;
            Count=0;
            foreach (var b in blocks)
            {
                b.First=Count;
                b.Filter(needle,needle.Length==0 ? null : Read(b,false));
                Count+=b.Visible;
            }
        }

        public Difference this[int index]
        {
            get
            {
                if (index<0 || index>=Count) throw new ArgumentOutOfRangeException("index");
                int lo=0,hi=blocks.Count;
                while (lo<hi)
                {
                    int mid=(lo+hi)/2;
                    var block=blocks[mid];
                    if (block.First+block.Visible<=index) lo=mid+1;
                    else hi=mid;
                }
                var b=blocks[lo];
                int n=index-b.First;
                var rows=Read(b);
                if (b.Matches==null) return rows[n];
                for (int i=0;i<b.Size;i++)
                    if (b.Matches[i] && n--==0) return rows[i];
                throw new InvalidOperationException();
            }
        }

        public int IndexOf(Difference item)
        {
            if (item==null) return -1;
            int at=LowerBound(item.Page);
            if (at==blocks.Count || blocks[at].Page!=item.Page) return -1;
            var b=blocks[at];
            if (b.Visible==0) return -1;
            var rows=Read(b);
            int index=b.First;
            for (int i=0;i<b.Size;i++)
            {
                if (b.Matches!=null && !b.Matches[i]) continue;
                if (rows[i].SameTarget(item)) return index;
                index++;
            }
            return -1;
        }

        // F3 navigates the document, independently of the panel's filter.
        public Difference Adjacent(int page,int direction)
        {
            int at=direction>0 ? LowerBound(page+1) : LowerBound(page)-1;
            if (at<0 || at>=blocks.Count) return null;
            var rows=Read(blocks[at]);
            return rows[direction>0 ? 0 : rows.Count-1];
        }

        public void Clear()
        {
            blocks.Clear();cache.Clear();filter="";
            Cached=Total=Count=0;
            lock (fileGate)
            {
                generation++;
                if (file!=null) { file.Dispose();file=null; }
            }
        }
        public void Dispose() { Clear(); }
    }
}
