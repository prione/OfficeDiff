
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    sealed partial class MainWindow
    {
        Task indexJob;
        bool scanFailed;
        readonly HashSet<int> ahead=new HashSet<int>();
        int through,scanPosition;
        CancellationTokenSource scan;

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
        void ClearResults()
        {
            CancelFilter();
            ahead.Clear();list.Rows.Clear();currentRows=new List<Difference>();
            through=scanPosition=0;scanFailed=false;
        }
        void ResetSearch()
        {
            StopScan();
            ClearResults();
            placeholder=true;search.Text="";
            if (search.Focused) spread.Focus();
            Hint();list.Selection=null;
            RefreshRows(true);
        }
        // The completed prefix is represented by one integer. Only direct
        // jumps ahead of the scanner need a separate entry, even for 100k tiles.
        void Advance(int n)
        {
            through=Math.Max(through,n);
            while (ahead.Remove(through+1)) through++;
            if (through>=pages) ahead.Clear();
        }

        List<Difference> Record(int n,List<Difference> rows)
        {
            if (n<=through || ahead.Contains(n)) return rows;
            list.Rows.Add(n,rows);
            if (n==through+1) Advance(n);
            else ahead.Add(n);
            return rows;
        }

        string ScanMessage()
        {
            if (scanFailed) return "検索エラー";
            if (filterJob!=null) return "一覧を絞り込んでいます…";
            if (session!=null && session.PendingRows) return "範囲と図形を確認中…";
            if (through<pages) return "確認中  "+scanPosition.ToString("N0")+" / "+pages.ToString("N0");
            string units=session!=null && session.Sheets!=null ? "範囲" : "ページ";
            return "全"+pages.ToString("N0")+units+"を確認済み";
        }
        void UpdateScanStatus(int position)
        {
            // FindSheet can inspect thousands of unchanged ranges between hits.
            // Keep that progress when the panel is toggled or the filter changes.
            scanPosition=Math.Max(scanPosition,position);
            scanStatus=ScanMessage();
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
                var complete=await owner.DisplayRange(1,ignore,1,token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    complete=complete.SelectMode(spaces.Active);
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
            RefreshRows(false);Arrange();spread.SuspendViewport(busy);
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
                    ignore=spaces.Active;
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
                        token.ThrowIfCancellationRequested();
                        if (hit.Resume!=0) { Advance(hit.Resume);continue; }
                        n=hit.Page;
                        rows=hit.Rows;
                    }
                    if (n==0) { Advance(pages);break; }
                    if (!ahead.Remove(n))
                    {
                        if (rows==null)
                        {
                            var visible=spread.VisiblePair(n);
                            rows=visible==null ? await owner.ScanForList(n,ignore,token,current) : owner.Entries(n,visible);
                        }
                        token.ThrowIfCancellationRequested();
                        list.Rows.Add(n,rows);
                    }
                    Advance(n);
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
    }
}
