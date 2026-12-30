using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    sealed partial class RenderSession
    {
        // Select in file order before reading anything. Either both sides
        // can use cells or both must go through the graphics comparison.
        PagePair ReadPlain(int n,bool ignore,bool display,CancellationToken token)
        {
            if (tileIndex==null || PendingRows) return null;
            int i=tileIndex[0][n-1],j=tileIndex[1][n-1];
            if (i==Int32.MaxValue || j==Int32.MaxValue) return null;
            var a=direct[0].Tiles[i];
            var b=direct[1].Tiles[j];
            if (!direct[0].PlainCells(a) || !direct[1].PlainCells(b)) return null;
            if (display && (a.Index.Merges!=null || b.Index.Merges!=null)) return null;
            PrepareJump(a,b,a.Row,token);
            var pair=CompareRange(a,b,ignore,token);
            matches[SearchKey(n,ignore,true)]=pair.Changed;
            return pair;
        }

        PagePair CompareRange(Package.Tile a,Package.Tile b,bool ignore,CancellationToken token)
        {
            var x=direct[0].CellsOnly(a,token);
            var y=direct[1].CellsOnly(b,token);
            var pair=new PagePair { Left=reverseOrder ? y : x,Right=reverseOrder ? x : y,Before=new Marks(),After=new Marks() };
            PagePair.CompareCells(pair.Left.Cells,pair.Right.Cells,ignore,pair.Before,pair.After);
            Package.CompareStructure(pair.Left.Tile,pair.Right.Tile,pair);
            return pair;
        }

        // All display requests consume, rather than copy, a prefetched pair.
        PagePair Acquire(int n,bool ignore,bool allowCells,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var pair=Cached(n,ignore);
            if (pair!=null) nearby.Remove(n);
            else if (allowCells) pair=ReadPlain(n,ignore,true,token);
            if (pair==null) pair=ReadCore(n,ignore,token,true);
            if (!allowCells) return pair;
            try
            {
                token.ThrowIfCancellationRequested();
                return pair.PrepareModes(ignore,pendingAlignment && PendingRows);
            }
            catch { pair.Dispose();throw; }
        }

        public Task<PagePair> Display(int n,bool ignore,CancellationToken token)
        {
            return Submit(()=>Acquire(n,ignore,false,token));
        }

        internal Task<PagePair> DisplayRange(int n,bool ignore,int divisor,CancellationToken token)
        {
            return Submit(()=>{
                var pair=Acquire(n,ignore,true,token);
                try
                {
                    Reduce(pair.Left,divisor);
                    Reduce(pair.Right,divisor);
                    return pair;
                }
                catch { pair.Dispose();throw; }
            });
        }

        // Downsample only for display. Comparison always uses native pixels.
        static void Reduce(PageFrame frame,int divisor)
        {
            if (frame==null || frame.Page==null) return;
            frame.ReleaseLayer();
            if (divisor==1) return;
            var original=frame.Page;
            frame.Page=new Bitmap(original,Math.Max(1,original.Width/divisor),Math.Max(1,original.Height/divisor));
            frame.Pool.Return(original);
        }
    }
}
