using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    // A single background worker owns both documents and draws only requested ranges.
    sealed partial class RenderSession : IDisposable
    {
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Package[] direct = new Package[2];
        int[][] tileIndex;
        Alignment pagePlan;
        public string[] Sheets { get; private set; }
        public int[] SheetStarts { get; private set; }
        public int SheetIndex(int number)
        {
            int found = Array.BinarySearch(SheetStarts,number);
            return found < 0 ? ~found - 1 : found;
        }

        // A wider sheet in one revision must not shift all subsequent ranges.
        void AlignSheets()
        {
            // Most revisions have the same range coordinates. Avoid tuple,
            // sort and dictionary allocation on that path.
            var left=direct[0].Tiles;
            var right=direct[1].Tiles;
            if (left.Count==right.Count)
            {
                int n=0;
                while (n<left.Count && left[n].Sheet==right[n].Sheet &&
                    left[n].Row==right[n].Row && left[n].Col==right[n].Col) n++;
                if (n==left.Count)
                {
                    var keys=new List<string>();
                    var offsets=new List<int>();
                    var identity=new int[n];
                    for (int j=0;j<n;j++)
                    {
                        identity[j]=j;
                        if (j!=0 && left[j].Sheet==left[j-1].Sheet) continue;
                        keys.Add(left[j].Sheet); offsets.Add(j+1);
                    }
                    Sheets=keys.ToArray(); SheetStarts=offsets.ToArray();
                    tileIndex=new[]{identity,identity}; Counts=new[]{n,n};
                    return;
                }
            }
            var all = direct[0].Tiles.Concat(direct[1].Tiles).GroupBy(x => x.Sheet);
            var sheets = new List<string>();
            var starts = new List<int>();
            var both = new List<Tuple<string,int,int>>();
            foreach (var group in all)
            {
                sheets.Add(group.Key);
                starts.Add(both.Count+1);
                both.AddRange(group.Select(t => Tuple.Create(t.Sheet,t.Row,t.Col)).Distinct()
                    .OrderBy(k => k.Item2).ThenBy(k => k.Item3));
            }
            Sheets = sheets.ToArray();
            SheetStarts = starts.ToArray();
            tileIndex = new int[2][];
            for (int i = 0; i < 2; i++)
            {
                var map = new Dictionary<Tuple<string,int,int>,int>();
                foreach (var view in direct[i].Tiles) map[Tuple.Create(view.Sheet,view.Row,view.Col)] = map.Count;
                tileIndex[i] = both.Select(k => map.ContainsKey(k) ? map[k] : Int32.MaxValue).ToArray();
            }
            Counts = new[] {both.Count,both.Count};
        }
        public int[] Counts { get; private set; }
        public string Engine { get { return "直接表示"; } }
        public string Kind { get; private set; }
        public bool MixedFormats { get; private set; }
        public int Pages { get { return pagePlan==null ? Math.Max(Counts[0], Counts[1]) : pagePlan.Length; } }
        public bool Swapped;
        // Snapshot the UI choice for each job. Only the worker reads/writes
        // reverseOrder, including when publishing a prefetched result.
        bool reverseOrder;

        public RenderSession()
        {
            new Thread(Work) { IsBackground = true }.Start();
        }

        void Work()
        {
            try { foreach (var job in queue.GetConsumingEnumerable()) job(); }
            finally
            {
                ClearPrefetch();
                foreach (var book in direct) if (book != null) book.Dispose();
            }
        }

        Task<T> Submit<T>(Func<T> job)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool order=Swapped;
            queue.Add(delegate {
                reverseOrder=order;
                try { result.SetResult(job()); }
                catch (Exception ex) { result.SetException(ex); }
            });
            return result.Task;
        }

        public void Dispose() { queue.CompleteAdding(); }

        public Task<int> Start(string[] paths, CancellationToken token)
        {
            return Open(paths,token,false);
        }

        bool pendingAlignment;
        public bool PreviewArt { get { return pendingAlignment || direct[0].PreviewArt || direct[1].PreviewArt; } }
        public bool PendingRows { get { return direct[0]!=null && direct[1]!=null && (direct[0].PendingRows || direct[1].PendingRows); } }

        public Task<int> Open(string[] paths,CancellationToken token,bool preview)
        {
            return Submit(() => OpenCore(paths,token,preview));
        }

        // Keep the two operations on the same owning thread, with no UI
        // round trip before the first page. Command-line requests can run
        // while the Form and its controls are still being constructed.
        public Task<PagePair> OpenFirst(string[] paths,bool ignore,CancellationToken token)
        {
            return Submit(() => {
                OpenCore(paths,token,true);
                return Acquire(1,ignore,true,token);
            });
        }

        int OpenCore(string[] paths,CancellationToken token,bool preview)
        {
            Parallel.Invoke(new ParallelOptions {CancellationToken=token},
                ()=>direct[0]=Package.Direct(paths[0],token,preview,true),
                ()=>direct[1]=Package.Direct(paths[1],token,preview,true));
            Kind = direct[0].Kind;
            if (Kind != direct[1].Kind)
                throw new InvalidOperationException("同じ種類のファイルを選んでください。");
            MixedFormats = direct[0].IsBinary != direct[1].IsBinary;
            if (Kind=="Word") direct[0].PairWord(direct[1],token);
            if (Kind=="PowerPoint" || Kind=="Visio") pagePlan=direct[0].PairPages(direct[1],token);
            Counts = new[] { direct[0].PageCount, direct[1].PageCount };
            if (Kind == "Excel")
            {
                if (!preview && PendingRows) CompleteRows(token);
                else
                {
                    pendingAlignment=direct[0].PairRows(direct[1],token,PendingRows);
                    AlignSheets();IndexGrid();
                }
            }
            return Pages;
        }

        public Task<int> FinishRows(CancellationToken token)
        {
            return Submit(() => { CompleteRows(token); return Pages; });
        }

        void CompleteRows(CancellationToken token)
        {
            // Each stream has one owner. Only the independent left and right
            // workbooks are read in parallel, never two ranges of the same ZIP.
            List<Package.Tile> left=null,right=null;
            Parallel.Invoke(new ParallelOptions { CancellationToken=token },
                ()=>{ direct[0].MeasureSheets(token);left=direct[0].PrepareTiles(token,true); },
                ()=>{ direct[1].MeasureSheets(token);right=direct[1].PrepareTiles(token,true); });
            token.ThrowIfCancellationRequested();
            direct[0].ApplyTiles(left);
            direct[1].ApplyTiles(right);
            ClearPrefetch();
            matches.Clear();
            direct[0].PairRows(direct[1],token,false);
            AlignSheets();IndexGrid();
        }

        static void PrepareJump(Package.Tile a,Package.Tile b,int row,CancellationToken token)
        {
            var x=a.Index.Store;
            var y=b.Index.Store;
            if (x==null || y==null || !x.Distant(row) || !y.Distant(row)) return;
            Parallel.Invoke(new ParallelOptions { CancellationToken=token },
                () => x.Prepare(row,token), () => y.Prepare(row,token));
        }

        PageFrame Draw(int side,int number,CancellationToken token,bool scanOnly,PageFrame reference=null)
        {
            int index = tileIndex == null ? number-1 : tileIndex[side][number-1];
            if (pagePlan!=null)
            {
                index=(side==0 ? pagePlan.Left : pagePlan.Right).Source(index);
                if (index<0) return null;
            }
            var result=direct[side].Draw(index,token,reference,scanOnly);
            if (result!=null) result.SourcePage=index+1;
            return result;
        }

        public Task<PagePair> Read(int number, bool ignore, CancellationToken token, bool align = true)
        {
            return Submit(() => ReadCore(number,ignore,token,align));
        }

        PagePair ReadCore(int number,bool ignore,CancellationToken token,bool align,bool scanOnly=false)
        {
            token.ThrowIfCancellationRequested();
            if (number < 1 || number > Pages) throw new ArgumentOutOfRangeException("number");
            if (tileIndex!=null && tileIndex[0][number-1]!=Int32.MaxValue && tileIndex[1][number-1]!=Int32.MaxValue)
            {
                var first=direct[0].Tiles[tileIndex[0][number-1]];
                PrepareJump(first,direct[1].Tiles[tileIndex[1][number-1]],first.Row,token);
            }
            var pair = new PagePair();
            try
            {
                int a = reverseOrder ? 1 : 0;
                int b = 1-a;
                // Keep the same Open XML reference even when the user swaps sides.
                bool match = align && MixedFormats;
                if (match && direct[a].IsBinary)
                {
                    pair.Right = Draw(b,number,token,scanOnly);
                    pair.Left = Draw(a,number,token,scanOnly,pair.Right);
                }
                else
                {
                    pair.Left = Draw(a,number,token,scanOnly);
                    pair.Right = Draw(b,number,token,scanOnly,match ? pair.Left : null);
                }
                // Do not flash a page full of transient cell changes while
                // the rest of the sheet is being indexed for alignment.
                if (pendingAlignment && PendingRows) pair.Before=pair.After=new Marks();
                else pair.Compare(ignore);
                if (tileIndex!=null) matches[SearchKey(number,ignore,align)]=pair.Changed;
                return pair;
            }
            catch { pair.Dispose(); throw; }
        }

    }
}
