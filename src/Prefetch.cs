using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    sealed partial class RenderSession
    {
        // Worker-only. Never prefetch a distant range which would force a
        // sheet to inflate. Bound the two neighboring pairs to 16 MB of pixels.
        readonly Dictionary<int,PagePair> nearby=new Dictionary<int,PagePair>();
        bool prefetchIgnore,prefetchSwap;
        void ClearPrefetch()
        {
            foreach (var pair in nearby.Values) pair.Dispose();
            nearby.Clear();
        }

        PagePair Cached(int n,bool ignore)
        {
            PagePair pair;
            return prefetchIgnore==ignore && prefetchSwap==reverseOrder && nearby.TryGetValue(n,out pair) ? pair : null;
        }

        // Transfer ownership only for fully drawn pairs. A scan-only page has
        // no visible images and must never be handed to Display.
        void Remember(int n,bool ignore,PagePair pair)
        {
            if (prefetchIgnore!=ignore || prefetchSwap!=reverseOrder || nearby.Count>=2 || nearby.ContainsKey(n))
                ClearPrefetch();
            prefetchIgnore=ignore;
            prefetchSwap=reverseOrder;
            if (pair.Left!=null) pair.Left.ReleaseLayer();
            if (pair.Right!=null) pair.Right.ReleaseLayer();
            nearby.Add(n,pair);
        }

        void KeepNeighbors(int current,bool ignore)
        {
            if (prefetchIgnore!=ignore || prefetchSwap!=reverseOrder) { ClearPrefetch();return; }
            foreach (int n in new List<int>(nearby.Keys))
                if (Math.Abs(n-current)!=1)
                {
                    nearby[n].Dispose();
                    nearby.Remove(n);
                }
        }

        public Task<bool> Prefetch(int current,bool ignore,CancellationToken token)
        {
            return Submit(()=>{
                if (token.IsCancellationRequested || PendingRows) return false;
                KeepNeighbors(current,ignore);
                foreach (int n in new[]{current+1,current-1})
                {
                    if (n<1 || n>Pages || token.IsCancellationRequested || queue.Count>0 || nearby.ContainsKey(n)) continue;
                    if (tileIndex!=null)
                    {
                        bool skip=false;
                        for (int side=0;side<2;side++)
                        {
                            int ix=tileIndex[side][n-1];
                            if (ix==Int32.MaxValue) continue;
                            var tile=direct[side].Tiles[ix];
                            if ((tile.Index.Store!=null && tile.Index.Store.Distant(tile.Row)) ||
                                (tile.Drawings!=null && tile.Drawings.Count>128)) skip=true;
                        }
                        if (skip) continue;
                    }
                    PagePair pair=null;
                    try
                    {
                        pair=ReadCore(n,ignore,token,true);
                        token.ThrowIfCancellationRequested();
                        Remember(n,ignore,pair);
                        pair=null;
                    }
                    catch (Exception) { return false; } // Foreground reads report errors normally.
                    finally { if (pair!=null) pair.Dispose(); }
                }
                return nearby.Count>0;
            });
        }

    }

    sealed partial class MainWindow
    {
        CancellationTokenSource lookAhead;
        async void WarmNeighbors()
        {
            if (busy || closed || !Viewing || pages<2 || lookAhead!=null) return;
            if (spread.IsSheet || session.Kind=="Word" || session.PendingRows) return;
            var source=lookAhead=new CancellationTokenSource();
            try
            {
                await Task.Delay(175,source.Token);
                source.Token.ThrowIfCancellationRequested();
                await session.Prefetch(current,spaces.Active,source.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (lookAhead==source) lookAhead=null;
                source.Dispose();
            }
        }
    }
}
