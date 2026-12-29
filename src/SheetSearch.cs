using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal bool PlainCells(Tile tile)
        {
            return tile.Drawings==null && cellPictures.Count==0;
        }

        internal PageFrame CellsOnly(Tile tile,CancellationToken token)
        {
            // Grid lines and text layout are display-only. Pictures and shapes
            // still go through the normal graphics and connector comparison.
            token.ThrowIfCancellationRequested();
            stop=token;
            return new PageFrame { Tile=tile,FirstColumn=tile.Col,FirstRow=tile.Row,Cells=ReadCells(tile) };
        }

        // Equal worksheet bytes are conclusive only when all referenced style
        // indices mean the same thing. Shared strings are checked separately.
        internal bool CanCompareRows(Package other)
        {
            if (cellPictures.Count!=0 || other.cellPictures.Count!=0 || looks.Length!=other.looks.Length) return false;
            for (int i=0;i<looks.Length;i++)
                if (!looks[i].SameSurface(other.looks[i]) || looks[i].Ink.ToArgb()!=other.looks[i].Ink.ToArgb())
                    return false;
            return true;
        }

        internal bool SameRows(Tile tile,Package other,Tile second,CancellationToken token)
        {
            stop=other.stop=token;
            return tile.Index.RowMap==null && second.Index.RowMap==null &&
                tile.Index.ColMap==null && second.Index.ColMap==null &&
                tile.Index.Store!=null && second.Index.Store!=null &&
                tile.Index.Store.EqualRows(second.Index.Store,tile.Row,hasStrings || other.hasStrings);
        }

        // null means a pixel comparison is required. Different encodings can
        // represent identical pixels, so bytes alone cannot establish a change.
        internal bool? CheckTile(Tile tile,Package other,Tile second,bool ignore,bool sameRows,CancellationToken token)
        {
            stop=other.stop=token;
            if (CompareStructure(tile,second,null)) return true;
            int inlineCount=0;
            long inlineSize=0;
            if (!sameRows)
            {
                var x=ReadCells(tile);
                var y=other.ReadCells(second);
                if (PagePair.CompareCells(x,y,ignore)) return true;
                if (cellPictures.Count!=0 || other.cellPictures.Count!=0)
                    for (int i=0;i<x.Length;i++)
                    {
                        string lpic=x[i]==null ? null : x[i].Picture;
                        string rpic=y[i]==null ? null : y[i].Picture;
                        if (lpic==null && rpic==null) continue;
                        if (lpic==null || rpic==null) return null;
                        var source=Source(lpic,null,false);
                        inlineSize+=source.Length;
                        if (++inlineCount>MaxPagePictures || inlineSize>PageBudget ||
                            !SamePicture(source,other,other.Source(rpic,null,false),true)) return null;
                    }
            }
            if (tile.Drawings==null && second.Drawings==null) return false;
            if (CompareFlow(tile,second,ignore,null)) return true;
            int l=0,r=0;
            for (;;)
            {
                var a=NextPicture(tile.Drawings,ref l);
                var b=NextPicture(second.Drawings,ref r);
                if (a==null && b==null) return false;
                if (a==null || b==null || a.Bounds!=b.Bounds) return null;
                var left=Source(a.Path,a.Bytes,false);
                if (inlineCount>0 && (++inlineCount>MaxPagePictures || (inlineSize+=left.Length)>PageBudget)) return null;
                if (!SamePicture(left,other,other.Source(b.Path,b.Bytes,false),false)) return null;
            }
        }

        static SheetDrawing NextPicture(List<SheetDrawing> list,ref int i)
        {
            if (list!=null)
                while (i<list.Count)
                {
                    var drawing=list[i++];
                    if (drawing.Path!=null || drawing.Bytes!=null) return drawing;
                }
            return null;
        }
    }

    sealed partial class RenderSession
    {
        // The scanner only publishes descriptors. It never needs to hand a
        // bitmap to the UI, even for documents requiring visual comparison.
        public Task<List<Difference>> ScanEntries(int n,bool ignore,CancellationToken token)
        {
            return ScanForList(n,ignore,token,0);
        }

        internal Task<List<Difference>> ScanForList(int n,bool ignore,CancellationToken token,int current)
        {
            return Submit(()=>{
                token.ThrowIfCancellationRequested();
                var ready=Cached(n,ignore);
                if (ready!=null) return Entries(n,ready);
                var cells=ReadPlain(n,ignore,false,token);
                if (cells!=null)
                    using (cells) return Entries(n,cells);
                bool keep=current>0 && Math.Abs(n-current)==1 && !PendingRows;
                var drawn=ReadCore(n,ignore,token,true,!keep);
                try
                {
                    var rows=Entries(n,drawn);
                    token.ThrowIfCancellationRequested();
                    if (keep)
                    {
                        KeepNeighbors(current,ignore);
                        Remember(n,ignore,drawn);
                        drawn=null;
                    }
                    return rows;
                }
                finally { if (drawn!=null) drawn.Dispose(); }
            });
        }

        // Style tables do not change during a comparison. Check them
        // only once, including when a hit yields back to the UI.
        bool? sameStyles;
        bool CanCompareRows
        {
            get
            {
                if (!sameStyles.HasValue) sameStyles=direct[0].CanCompareRows(direct[1]);
                return sameStyles.Value;
            }
        }

        readonly Dictionary<int,bool> matches=new Dictionary<int,bool>();
        int SearchKey(int page,bool ignore,bool align)
        {
            return page*8+(reverseOrder ? 4 : 0)+(ignore ? 1 : 0)+(align ? 2 : 0);
        }

        internal struct SheetHit
        {
            internal int Page;
            internal int Resume;
            internal List<Difference> Rows;
        }

        internal Task<SheetHit> FindSheetEntries(int from,bool ignore,CancellationToken token,IProgress<int> progress,int current=0)
        {
            return Submit(()=>FindSheetCore(from,1,ignore,true,token,progress,true,current));
        }

        // One worker job per search instead of a UI round trip and two large
        // bitmaps for every tile. Stop as soon as the next change is known.
        public Task<int> FindSheet(int from,int direction,bool ignore,bool align,CancellationToken token,IProgress<int> progress)
        {
            return Submit(()=>FindSheetCore(from,direction,ignore,align,token,progress,false).Page);
        }

        SheetHit FindSheetCore(int from,int direction,bool ignore,bool align,CancellationToken token,
            IProgress<int> progress,bool includeRows,int current=0)
        {
            var hit=new SheetHit();
            if (tileIndex==null || (direction!=1 && direction!=-1))
                throw new ArgumentException("検索する範囲が不正です。");
            bool fast=CanCompareRows;
            Package.Tile previous=null;
            bool equal=false;
            var timer=Stopwatch.StartNew();
            for (int n=from+direction;n>=1 && n<=Pages;n+=direction)
            {
                token.ThrowIfCancellationRequested();
                if (progress!=null && timer.ElapsedMilliseconds>=150)
                {
                    progress.Report(n);
                    timer.Restart();
                }
                int key=SearchKey(n,ignore,align);
                bool changed;
                if (!matches.TryGetValue(key,out changed))
                {
                    int left=tileIndex[0][n-1], right=tileIndex[1][n-1];
                    if (left==Int32.MaxValue || right==Int32.MaxValue) changed=true;
                    else
                    {
                        var a=direct[0].Tiles[left];
                        var b=direct[1].Tiles[right];
                        if (previous==null || previous.Index!=a.Index || previous.Row!=a.Row)
                        {
                            if (direction<0) PrepareJump(a,b,a.Row,token);
                            else if (a.Row>=128 && a.Row%2048==128)
                                PrepareJump(a,b,Math.Min(a.Row+2016,Math.Min(a.Index.LastRow,b.Index.LastRow)),token);
                            equal=fast && direct[0].SameRows(a,direct[1],b,token);
                            previous=a;
                        }
                        changed=CheckRange(n,a,b,ignore,align,equal,includeRows,current,token,out hit.Rows);
                    }
                    matches[key]=changed;
                }
                if (changed) { hit.Page=n;break; }
                // Yield to a visible scroll request without losing completed work.
                if (includeRows && queue.Count!=0) { hit.Resume=n;break; }
            }
            return hit;
        }

        bool CheckRange(int n,Package.Tile a,Package.Tile b,bool ignore,bool align,bool equal,
            bool includeRows,int current,CancellationToken token,out List<Difference> rows)
        {
            rows=null;
            // Emit plain-cell marks while the cells are in hand.
            if (includeRows && !equal && direct[0].PlainCells(a) && direct[1].PlainCells(b))
            {
                using (var cells=CompareRange(a,b,ignore,token))
                {
                    if (cells.Changed) rows=Entries(n,cells);
                    return cells.Changed;
                }
            }
            bool? result=direct[0].CheckTile(a,direct[1],b,ignore,equal,token);
            if (result.HasValue) return result.Value;

            // Different picture encodings require a pixel comparison.
            var pair=ReadCore(n,ignore,token,align);
            try
            {
                bool changed=pair.Changed;
                token.ThrowIfCancellationRequested();
                if (changed && includeRows) rows=Entries(n,pair);
                bool neighbor=current>0 && Math.Abs(n-current)==1 && !PendingRows;
                if (align && (neighbor || (changed && !includeRows)))
                {
                    if (neighbor) KeepNeighbors(current,ignore);
                    Remember(n,ignore,pair);
                    pair=null;
                }
                return changed;
            }
            finally { if (pair!=null) pair.Dispose(); }
        }
    }
}
