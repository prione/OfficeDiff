
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class MainWindow
    {
        RenderSession session;
        Launch startup;
        // Start reading command-line inputs while Windows creates the controls.
        internal sealed class Launch
        {
            internal readonly RenderSession Owner=new RenderSession();
            internal readonly CancellationTokenSource Source=new CancellationTokenSource();
            internal readonly Task<PagePair> First;
            public Launch(string[] args)
            {
                First=Owner.OpenFirst(new[]{args[0],args[1]},true,Source.Token);
            }

            // Ownership normally moves to Navigate on Shown. A window closed
            // earlier must also stop the worker and release any completed pair.
            internal void Abandon()
            {
                Source.Cancel();
                Owner.Dispose();
                First.ContinueWith(t=>{
                    if (t.Status==TaskStatus.RanToCompletion) t.Result.Dispose();
                    else if (t.IsFaulted) GC.KeepAlive(t.Exception);
                    Source.Dispose();
                },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
        }
        int current=1,pages;
        CancellationTokenSource request;
        bool swapped;
        List<Difference> currentRows=new List<Difference>();

        void ReleasePair()
        {
            spread.CloseViewport();
            var pair=spread.Pair;
            spread.Pair=null;
            if (pair!=null) pair.Dispose();
        }
        void CloseSession()
        {
            StopWatching();
            StopScan();
            CancelFilter();
            if (request!=null) request.Cancel();
            ReleasePair();
            if (session!=null) session.Dispose();
            session=null;indexJob=null;
            current=1;pages=0;swapped=false;
        }
        void Home()
        {
            if (busy) return;
            CloseSession();
            baseRevision=null;
            files[0]=files[1]=titles[0]=titles[1]=null;
            Text="OfficeDiff";status="";
            ResetSearch();Arrange();
        }
        void Cancel()
        {
            if (request==null) return;
            status="中止しています…";request.Cancel();Invalidate();
        }

        void LoadFiles()
        {
            if (busy) return;
            CloseSession();
            ResetSearch();
            spaces.Active=true;
            SetZoom(0);
            session=startup==null ? new RenderSession() : startup.Owner;
            Text=FileLabel(0)+"  →  "+FileLabel(1);
            Navigate(1,opening:true);
        }

        // A quick jump should not invalidate every toolbar button twice.
        async void ShowBusy(CancellationTokenSource source)
        {
            await Task.Delay(130);
            if (request==source && !closed) Arrange();
        }

        // Publish just the requested pair to the UI. The session serializes
        // workbook access, so a jump can preempt a scan without a second reader.
        async void Navigate(int n,int direction=0,Difference jump=null,bool opening=false,bool reset=false)
        {
            if (busy || session==null || closed || (!opening && (n<1 || (n>pages && indexJob==null)))) return;
            // If the initial index is being published, reuse it. Only the
            // search and speculative work are preempted by navigation.
            var indexing=indexJob;
            if (indexing==null) StopScan();
            busy=true;
            spread.SuspendViewport(true);
            var owner=session;
            var watch=Stopwatch.StartNew();
            var launch=startup;
            startup=null;
            var source=request=launch==null ? new CancellationTokenSource() : launch.Source;
            var token=source.Token;
            var progress=new Progress<int>(p=>{ if (!closed && request==source && !token.IsCancellationRequested) {
                status="差分を検索中   "+p.ToString("N0")+" / "+pages.ToString("N0"); Invalidate(); } });
            status=direction==0 ? "比較しています…" : "差分を検索しています…";
            if (opening) Arrange();
            else ShowBusy(source);
            PagePair pending=null;
            bool committed=false;
            try
            {
                if (opening)
                {
                    pending=await (launch==null ? owner.OpenFirst((string[])files.Clone(),spaces.Active,token) : launch.First);
                    pages=owner.Pages;
                }
                else if (indexing!=null) { await indexing;StopScan(); }
                else if (owner.PendingRows) pages=await owner.FinishRows(token);
                token.ThrowIfCancellationRequested();
                owner.Swapped=swapped;
                bool ignore=spaces.Active;
                if (direction!=0 && owner.Sheets!=null)
                    n=await owner.FindSheet(n,direction,ignore,true,token,progress);
                else if (direction!=0) n+=direction;
                if (!opening && !reset && direction==0 && indexing==null)
                    pending=spread.TakeRange(n);
                while (n>0 && n<=pages)
                {
                    if (pending==null) pending=await owner.DisplayRange(n,ignore,1,token);
                    token.ThrowIfCancellationRequested();
                    if (direction==0 || pending.Changed) break;
                    pending.Dispose();pending=null;
                    if (owner.Sheets!=null) break;
                    if (watch.ElapsedMilliseconds>180) ((IProgress<int>)progress).Report(n);
                    n+=direction;
                }
                if (pending==null) { status="この方向にほかの差分はありません";return; }
                var items=(!reset ? list.Rows.InMemory(n) : null)??owner.Entries(n,pending);
                System.Drawing.Point? keep=reset && Viewing ? (System.Drawing.Point?)spread.ScrollOffset : null;
                if (reset) ResetSearch();
                ReleasePair();
                spread.Pair=pending;pending=null;
                committed=true;
                current=n;
                if (opening || swapPending) RefreshEditAccess();
                number.Text=n.ToString();
                if (opening && owner.Sheets!=null) SetSheetZoom(Array.IndexOf(SheetPercents,100));
                AttachView(n,keep);
                currentRows=owner.PendingRows && owner.PreviewArt ? new List<Difference>() : Record(n,items);
                if (jump==null && direction!=0 && currentRows.Count>0)
                    jump=direction>0 ? currentRows.First() : currentRows.Last();
                Reveal(jump);
                status=spread.IsSheet ? GridHint : spread.Pair.Changed ? "この表示範囲に差分があります" : "この表示範囲に差分はありません";
                elapsed=watch.ElapsedMilliseconds.ToString("N0")+" ms";
                if (owner.PendingRows) status="先頭を表示中　残りの範囲と図形を確認しています…";
            }
            catch (Exception ex)
            {
                if (closed) return;
                bool cancelled=source.IsCancellationRequested;
                if (!committed && reset)
                {
                    if (swapPending) { ReverseNames();swapped=!swapped;owner.Swapped=swapped; }
                    else spaces.Active=!spaces.Active;
                }
                if (opening && !committed) { CloseSession();Text="OfficeDiff"; }
                status=cancelled ? "比較を中止しました" : "比較できませんでした";
                if (!cancelled)
                    MessageBox.Show(this,ex.GetBaseException().Message,"OfficeDiff",MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
            finally
            {
                if (pending!=null) pending.Dispose();
                swapPending=false;
                FinishNavigation(source,opening);
            }
        }

        void FinishNavigation(CancellationTokenSource source,bool opening)
        {
            request=null;source.Dispose();busy=false;
            if (closed) return;
            RefreshRows(false);Arrange();
            // The preview's range numbers become obsolete during indexing.
            spread.SuspendViewport(Viewing && session.PendingRows);
            if (opening && Viewing) spread.Focus();
            StartScan();
            if (scan==null) WarmNeighbors();
        }

        void ToggleRail()
        {
            showRail=!showRail;
            Arrange();panel.Invalidate();
            if (showRail)
            {
                RefreshRows(false);
                if (list.Selection!=null) list.Reveal(list.Selection);
            }
        }
        void ToggleMarks()
        {
            mask.Active=spread.Highlight=!mask.Active;
            mask.Invalidate();spread.Invalidate();
        }
        void ChangeSpaces()
        {
            if (busy || !Viewing || closed) return;
            var watch=Stopwatch.StartNew();
            bool indexing=indexJob!=null;
            // A switch changes overlays only. Preserve the scroll anchor,
            // in-flight index and all raster surfaces owned by the viewport.
            spaces.Active=!spaces.Active;
            spaces.Invalidate();
            spread.SelectSpaces(spaces.Active);
            if (!indexing) StopScan();
            ClearResults();
            if (!placeholder) list.Rows.Filter(search.Text.Trim());
            list.Selection=null;
            if (!indexing || !session.PreviewArt)
                currentRows=Record(current,session.Entries(current,spread.Pair));
            status=indexing ? "先頭を表示中　残りの範囲と図形を確認しています…" :
                spread.IsSheet ? GridHint : spread.Pair.Changed ? "この表示範囲に差分があります" : "この表示範囲に差分はありません";
            elapsed=watch.ElapsedMilliseconds.ToString("N0")+" ms";
            RefreshRows(true);
            if (!indexing) StartScan();
        }
        void Reveal(Difference item)
        {
            if (item!=null && !mask.Active) ToggleMarks();
            if (showRail) list.Reveal(item);
            else list.Selection=item;
            spread.Reveal(item);
        }
        void Jump(Difference item)
        {
            if (item==null || busy) return;
            if (item.Page!=current) Navigate(item.Page,0,item);
            else Reveal(item);
        }
        void Step(int direction)
        {
            if (busy || !Viewing) return;
            int index=currentRows.FindIndex(row=>row.SameTarget(list.Selection));
            int target=index<0 ? direction>0 ? 0 : currentRows.Count-1 : index+direction;
            if (target>=0 && target<currentRows.Count) { Jump(currentRows[target]);return; }
            if (through==pages && indexJob==null)
            {
                var item=list.Rows.Adjacent(current,direction);
                if (item!=null) Jump(item);
                else { status="この方向にほかの差分はありません"; Invalidate(); }
            }
            else Navigate(current,direction);
        }
    }
}
