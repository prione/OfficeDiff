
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
        Task indexJob;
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
        int current=1,pages,through,scanPosition;
        CancellationTokenSource request,scan;
        bool scanFailed,swapped;
        readonly HashSet<int> known=new HashSet<int>();
        List<Difference> currentRows=new List<Difference>();

        void StopScan()
        {
            if (lookAhead!=null) { lookAhead.Cancel();lookAhead=null; }
            var source=scan;
            scan=null;
            if (source!=null) source.Cancel();
        }
        CancellationTokenSource filterJob;
        bool selectFirst;
        void CancelFilter()
        {
            if (filterJob!=null) filterJob.Cancel();
            filterJob=null;selectFirst=false;
        }
        async void ChangeFilter()
        {
            CancelFilter();
            string needle=search.Text.Trim();
            var source=filterJob=new CancellationTokenSource();
            try
            {
                if (needle.Length!=0 && list.Rows.Total>4096)
                {
                    UpdateScanStatus(through);
                    await Task.Delay(110,source.Token);
                }
                await list.Rows.FilterAsync(needle,source.Token);
                if (closed || source!=filterJob) return;
                filterJob=null;
                RefreshRows(true);
                if (selectFirst && list.Rows.Count!=0) Jump(list.Rows[0]);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (source==filterJob && !closed) status="絞り込めませんでした　"+ex.GetBaseException().Message;
            }
            finally
            {
                if (filterJob==source) { filterJob=null;RefreshRows(false); }
                source.Dispose();
            }
        }
        void ResetSearch()
        {
            StopScan();
            CancelFilter();
            known.Clear();list.Rows.Clear();currentRows=new List<Difference>();
            through=scanPosition=0;scanFailed=false;
            placeholder=true;search.Text="";
            if (search.Focused) spread.Focus();
            Hint();list.Selection=null;
            RefreshRows(true);
        }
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
                while (n>0 && n<=pages)
                {
                    if (pending==null) pending=await owner.Display(n,ignore,token);
                    token.ThrowIfCancellationRequested();
                    if (direction==0 || pending.Changed) break;
                    pending.Dispose();pending=null;
                    if (owner.Sheets!=null) break;
                    if (watch.ElapsedMilliseconds>180) ((IProgress<int>)progress).Report(n);
                    n+=direction;
                }
                if (pending==null) { status="この方向にほかの差分はありません";return; }
                var items=owner.Entries(n,pending);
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
                request=null;source.Dispose();busy=false;swapPending=false;
                if (!closed)
                {
                    RefreshRows(false);Arrange();spread.SuspendViewport(false);
                    if (opening && Viewing) spread.Focus();
                    StartScan();WarmNeighbors();
                }
            }
        }

        List<Difference> Record(int n,List<Difference> rows)
        {
            if (!known.Contains(n))
            {
                list.Rows.Add(n,rows);
                known.Add(n);
            }
            while (known.Contains(through+1)) through++;
            return rows;
        }

        void UpdateScanStatus(int position)
        {
            // FindSheet can inspect thousands of unchanged ranges between hits.
            // Keep that progress when the panel is toggled or the filter changes.
            scanPosition=Math.Max(scanPosition,position);
            scanStatus=scanFailed ? "検索エラー" : filterJob!=null ? "一覧を絞り込んでいます…" : session!=null && session.PendingRows ? "範囲と図形を確認中…" : through>=pages ? "全"+pages.ToString("N0")+(session!=null && session.Sheets!=null ? "範囲" : "ページ")+"を確認済み" :
                "確認中  "+scanPosition.ToString("N0")+" / "+pages.ToString("N0");
            if (spread.IsSheet && showRail) Invalidate(new System.Drawing.Rectangle(0,ClientSize.Height-D(StatusHeight),ClientSize.Width,D(StatusHeight)));
            int left=showRail ? railX : 0;
            int top=ClientSize.Height-D(showRail ? ScanTop : StatusHeight);
            Invalidate(new System.Drawing.Rectangle(left,top,ClientSize.Width-left,ClientSize.Height-top-(showRail ? D(StatusHeight) : 0)));
        }
        void RefreshRows(bool reset)
        {
            if (closed) return;
            UpdateScanStatus(through);
            // Hidden panels need no scrolling or list repainting.
            if (!showRail && !reset) return;
            string needle=placeholder ? "" : search.Text.Trim();
            bool done=through>=pages && (session==null || !session.PendingRows);
            list.EmptyMessage=scanFailed ? "差分を確認できませんでした" :
                filterJob!=null ? "一覧を絞り込んでいます…" : !done ? "差分を確認しています…" :
                needle!="" ? "該当する差分がありません" : "差分はありません";
            list.UpdateRows(reset);
            Invalidate();
        }
        async Task PublishIndex(RenderSession owner,bool ignore,CancellationToken token)
        {
            // Return to the message loop before any CPU-heavy indexing.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            int count=await owner.FinishRows(token);
            token.ThrowIfCancellationRequested();
            pages=count;
            var location=spread.ScrollOffset;
            if (owner.PreviewArt)
            {
                var complete=await owner.Read(1,ignore,token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var rows=owner.Entries(1,complete);
                    ReleasePair();
                    spread.Pair=complete;complete=null;
                    AttachView(1,spread.ScrollOffset);
                    currentRows=Record(1,rows);
                    Reveal(null);
                }
                finally { if (complete!=null) complete.Dispose(); }
            }
            else AttachView(1,location);
            status=GridHint;
            RefreshRows(false);Arrange();
        }

        async void StartScan()
        {
            if (closed || !Viewing || busy || scan!=null || scanFailed || (through>=pages && !session.PendingRows)) return;
            var source=scan=new CancellationTokenSource();
            var token=source.Token;
            var owner=session;
            bool ignore=spaces.Active;
            var progress=new Progress<int>(p=>{
                if (!closed && scan==source) UpdateScanStatus(p);
            });
            try
            {
                if (owner.PendingRows)
                {
                    try { await (indexJob=PublishIndex(owner,ignore,token)); }
                    finally { if (session==owner) indexJob=null; }
                    token.ThrowIfCancellationRequested();
                    if (busy) return;
                }
                else await Task.Delay(35,token);
                var repaint=Stopwatch.StartNew();
                while (through<pages)
                {
                    token.ThrowIfCancellationRequested();
                    int n=through+1;
                    List<Difference> rows=null;
                    if (owner.Sheets!=null)
                    {
                        var hit=await owner.FindSheetEntries(through,ignore,token,progress,current);
                        if (hit.Resume!=0) { through=Math.Max(through,hit.Resume);continue; }
                        n=hit.Page;
                        rows=hit.Rows;
                    }
                    token.ThrowIfCancellationRequested();
                    if (n==0) { through=pages;break; }
                    if (!known.Contains(n))
                    {
                        if (rows==null) rows=await owner.ScanForList(n,ignore,token,current);
                        token.ThrowIfCancellationRequested();
                        Record(n,rows);
                    }
                    through=Math.Max(through,n);
                    while (known.Contains(through+1)) through++;
                    if (repaint.ElapsedMilliseconds>=80)
                    {
                        RefreshRows(false);
                        repaint.Restart();
                    }
                    await Task.Yield();
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && !closed)
                {
                    scanFailed=true;
                    status="検索を停止しました   "+ex.GetBaseException().Message;
                }
            }
            finally
            {
                if (scan==source)
                {
                    scan=null;
                    if (!closed) { RefreshRows(false);WarmNeighbors(); }
                }
                source.Dispose();
            }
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
            if (busy) return;
            spaces.Active=!spaces.Active;spaces.Invalidate();
            if (Viewing) Navigate(current,reset:true);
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
