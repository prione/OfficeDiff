using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    // Watch the directory entry, not an open handle. Office usually writes a
    // temporary file and renames it over the original during a save.
    sealed class SavedFile : IDisposable
    {
        internal readonly string Path;
        readonly FileSystemWatcher watcher;
        int events;
        string accepted,previous;
        internal SavedFile(string path)
        {
            Path=path;
            try
            {
                watcher=new FileSystemWatcher(System.IO.Path.GetDirectoryName(path),System.IO.Path.GetFileName(path));
                watcher.NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName;
                watcher.Changed+=Changed;
                watcher.Created+=Changed;
                watcher.Deleted+=Changed;
                watcher.Renamed+=Changed;
                watcher.Error+=delegate { Interlocked.Increment(ref events); };
                watcher.EnableRaisingEvents=true;
            }
            catch (Exception)
            {
                // Some shared folders do not support notifications. The timer
                // also checks length and write time without reading file data.
                if (watcher!=null) watcher.Dispose();
                watcher=null;
            }
            accepted=previous=Stamp();
        }
        void Changed(object sender,FileSystemEventArgs e) { Interlocked.Increment(ref events); }
        public string Stamp()
        {
            var info=new FileInfo(Path);
            try
            {
                if (!info.Exists || info.Length==0) return null;
                return Volatile.Read(ref events)+"/"+info.LastWriteTimeUtc.Ticks+"/"+info.Length;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
        public bool Stable(string value)
        {
            bool settled=value==previous;
            previous=value;
            return settled;
        }
        public bool Pending(string value) { return value!=accepted; }
        public void Accept(string value) { accepted=previous=value; }
        public void Dispose() { if (watcher!=null) watcher.Dispose(); }
    }

    sealed partial class MainWindow
    {
        string baseRevision;
        Action<string> launchOffice=OfficeEditor.Open;
        readonly List<SavedFile> watched=new List<SavedFile>();
        System.Windows.Forms.Timer saveTimer;
        bool checking;
        int saveFailures;

        readonly bool[] editable=new bool[2];

        static bool IsDiskFile(string file) { return !String.IsNullOrEmpty(file) && file[0]!='\0'; }

        bool EditablePath(string file)
        {
            var format=OfficeFormat.ForPath(file);
            if (format==null || session==null || format.Kind!=session.Kind) return false;
            var path=Path.GetFullPath(file);
            if ((baseRevision!=null && String.Equals(path,Path.GetFullPath(baseRevision),StringComparison.OrdinalIgnoreCase)) ||
                path.Replace('\\','/').IndexOf("/.svn/",StringComparison.OrdinalIgnoreCase)>=0) return false;
            try { return (File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.Directory))==0; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Check the filesystem when the document or focus changes, not on every resize.
        void RefreshEditAccess()
        {
            bool changed=false;
            for (int i=0;i<2;i++)
            {
                bool allow=EditablePath(files[i]);
                if (editable[i]!=allow) { editable[i]=allow;changed=true; }
            }
            if (changed && !busy) Arrange();
        }

        void EditFile(int side)
        {
            if (busy || !Viewing) return;
            SavedFile added=null;
            try
            {
                if (!EditablePath(files[side]))
                {
                    RefreshEditAccess();
                    status="読み取り専用、または利用できないファイルです";
                    Invalidate();return;
                }
                string path=Path.GetFullPath(files[side]);
                if (!watched.Any(f=>String.Equals(f.Path,path,StringComparison.OrdinalIgnoreCase)))
                    added=new SavedFile(path);
                launchOffice(path);
                if (added!=null) watched.Add(added);
                if (saveTimer==null)
                {
                    saveTimer=new System.Windows.Forms.Timer { Interval=400 };
                    saveTimer.Tick+=delegate { RefreshSaved(false); };
                    saveTimer.Start();
                }
                status="上書き保存すると自動で再比較します";
                Invalidate();
            }
            catch (Exception ex)
            {
                if (added!=null) { watched.Remove(added);added.Dispose(); }
                MessageBox.Show(this,ex.GetBaseException().Message,"Office で編集",MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        }

        void StopWatching()
        {
            if (saveTimer!=null) { saveTimer.Dispose();saveTimer=null; }
            foreach (var f in watched) f.Dispose();
            watched.Clear();saveFailures=0;
        }

        async void RefreshSaved(bool manual)
        {
            if (closed || busy || !Viewing || checking) return;
            checking=true;
            var owner=session;
            var targets=watched.ToArray();
            try
            {
                var stamps=await Task.Run(()=>Array.ConvertAll(targets,f=>f.Stamp()));
                if (closed || busy || session!=owner) return;
                bool changed=false,stable=true;
                for (int i=0;i<targets.Length;i++)
                {
                    stable &= targets[i].Stable(stamps[i]);
                    changed |= targets[i].Pending(stamps[i]);
                }
                if (!manual && (!changed || !stable)) return;
                if (Array.IndexOf(stamps,null)>=0)
                {
                    status="保存先を確認中です。元のファイルが利用可能になると再比較します";
                    Invalidate();return;
                }
                // Do not cancel an index while it is being handed to the UI.
                // A failed re-open must leave a usable original document.
                if (indexJob!=null)
                {
                    try { await indexJob; }
                    catch (Exception) { return; } // StartScan reports the index error.
                    if (closed || busy || session!=owner) return;
                }
                await ReloadComparison(targets,stamps,manual);
            }
            finally { checking=false; }
        }

        // Retain the visible pair until the replacement is fully readable.
        // No prefetch, scan or page cache is carried between file versions.
        async Task ReloadComparison(SavedFile[] targets,string[] stamps,bool manual)
        {
            var original=session;
            int originalPage=current;
            var pending=new RenderSession { Swapped=swapped };
            var paths=(string[])files.Clone();
            if (swapped) Array.Reverse(paths);
            // Anchor to the unchanged file whenever possible. A new slide
            // or sheet range before it may change its comparison number.
            int side=spread.Pair.Left==null ? 1 : 0;
            if (spread.Pair.Right!=null && IsDiskFile(files[0]))
                for (int i=0;i<targets.Length;i++)
                    if (targets[i].Pending(stamps[i]) &&
                        String.Equals(targets[i].Path,Path.GetFullPath(files[0]),StringComparison.OrdinalIgnoreCase))
                        side=1;
            var frame=side==0 ? spread.Pair.Left : spread.Pair.Right;
            int physicalSide=swapped ? 1-side : side;
            var source=request=new CancellationTokenSource();
            var token=source.Token;
            var watch=Stopwatch.StartNew();
            PagePair pair=null;
            busy=true;
            spread.SuspendViewport(true);
            StopScan();
            status="保存内容を再比較しています…";
            ShowBusy(source);
            bool accept=false;
            try
            {
                int n=await pending.Reopen(paths,current,frame,physicalSide,token);
                token.ThrowIfCancellationRequested();
                pair=await pending.DisplayRange(n,spaces.Active,1,token);
                token.ThrowIfCancellationRequested();
                // A second save during opening supersedes this result.
                var after=await Task.Run(()=>Array.ConvertAll(targets,f=>f.Stamp()));
                token.ThrowIfCancellationRequested();
                if (!stamps.SequenceEqual(after)) { status="保存の完了を待っています…";return; }
                var rows=pending.Entries(n,pair);
                var chosen=list.Selection;
                var selected=chosen==null ? null : rows.FirstOrDefault(r=>r.Type==chosen.Type &&
                    r.Detail==chosen.Detail && r.Area==chosen.Area);
                ClearResults();
                if (!placeholder) list.Rows.Filter(search.Text.Trim());
                current=n;pages=pending.Pages;
                session=pending;pending=null;indexJob=null;
                RefreshEditAccess();
                var keep=spread.ScrollOffset;
                if (spread.IsSheet && session.Sheets!=null)
                {
                    var nextSheet=session.Layouts[session.SheetIndex(n)];
                    if (frame.Tile.Sheet!=session.Sheets[session.SheetIndex(n)]) keep=System.Drawing.Point.Empty;
                    else
                    {
                        var index=frame.Tile.Index;
                        var origin=spread.FirstCell;
                        int x=index.ColMap==null ? origin.X : index.ColMap.Source(origin.X);
                        int y=index.RowMap==null ? origin.Y : index.RowMap.Source(origin.Y);
                        if (x>=0 && y>=0)
                        {
                            var mapped=nextSheet.Position(physicalSide,x,y);
                            keep.Offset((mapped.X-origin.X)*spread.CellW,(mapped.Y-origin.Y)*spread.CellH);
                        }
                    }
                }
                else if (session.Kind=="Word")
                    keep.Offset(0,(n-originalPage)*spread.PageStep);
                ReleasePair();
                spread.Pair=pair;pair=null;
                original.Dispose();
                currentRows=Record(n,rows);
                number.Text=n.ToString();
                AttachView(n,keep);
                // Reveal would recenter the page, losing a manual pan.
                spread.Selection=list.Selection=selected;
                spread.Invalidate();
                elapsed=watch.ElapsedMilliseconds.ToString("N0")+" ms";
                status="再比較しました　"+(spread.IsSheet ? GridHint : spread.Pair.Changed ? "この範囲に差分があります" : "この範囲に差分はありません");
                accept=true;
            }
            catch (Exception ex)
            {
                if (closed) return;
                if (token.IsCancellationRequested) { status="再比較を中止しました。F5 で再試行";accept=true; }
                else if (!manual && ++saveFailures<5)
                {
                    status="保存の完了を待っています…";
                    if (saveTimer!=null) saveTimer.Interval=500*saveFailures;
                }
                else
                {
                    status="再比較できません。F5 で再試行　"+ex.GetBaseException().Message;
                    accept=true;
                }
            }
            finally
            {
                if (pair!=null) pair.Dispose();
                if (pending!=null) pending.Dispose();
                if (!closed && accept)
                {
                    for (int i=0;i<targets.Length;i++) targets[i].Accept(stamps[i]);
                    saveFailures=0;
                    if (saveTimer!=null) saveTimer.Interval=400;
                }
                FinishNavigation(source,false);
            }
        }
    }

    sealed partial class RenderSession
    {
        public Task<int> Reopen(string[] paths,int previous,PageFrame frame,int reference,CancellationToken token)
        {
            return Submit(()=>{
                int count=OpenCore(paths,token,false);
                int result=Math.Min(previous,count);
                if (Kind=="PowerPoint" || Kind=="Visio")
                {
                    var map=pagePlan==null ? null : reference==0 ? pagePlan.Left : pagePlan.Right;
                    return Math.Min(count,map==null ? frame.SourcePage : map.Position(frame.SourcePage-1)+1);
                }
                if (Sheets==null || frame.Cells==null) return result;
                int sheet=Array.IndexOf(Sheets,frame.Tile.Sheet);
                if (sheet<0) return result;
                int end=sheet+1<Sheets.Length ? SheetStarts[sheet+1]-1 : count;
                int distance=Int32.MaxValue;
                var source=frame.Tile.Index;
                int row=source.RowMap==null ? frame.Tile.Row : source.RowMap.Source(frame.Tile.Row);
                int col=source.ColMap==null ? frame.Tile.Col : source.ColMap.Source(frame.Tile.Col);
                for (int i=SheetStarts[sheet]-1;i<end;i++)
                {
                    int side=tileIndex[reference][i]==Int32.MaxValue ? 1-reference : reference;
                    var tile=direct[side].Tiles[tileIndex[side][i]];
                    int y=frame.Tile.Row,x=frame.Tile.Col;
                    if (side==reference)
                    {
                        if (row>=0) y=tile.Index.RowMap==null ? row : tile.Index.RowMap.Position(row);
                        if (col>=0) x=tile.Index.ColMap==null ? col : tile.Index.ColMap.Position(col);
                    }
                    int d=Math.Abs(tile.Row-y/Package.Rows*Package.Rows)+Math.Abs(tile.Col-x/Package.Columns*Package.Columns);
                    if (d<distance) { distance=d;result=i+1; }
                    if (d==0) break;
                }
                return result;
            });
        }
    }
}
