using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        // One document position for both panes. The small 12 x 32 work units
        // are private to the renderer, not boundaries for input or navigation.
        RenderSession book;
        int primary,firstSide,divisor=1,loading;
        bool ignoreSpaces,paused,followScroll;
        internal Point ScrollOffset { get;private set; }
        internal bool LoadingRange { get { return reading!=null; } }
        internal event Action<int> RangeChanged;
        internal event Action PositionChanged;
        internal event Action<string> RangeError;
        CancellationTokenSource reading;
        readonly Dictionary<int,PagePair> cache=new Dictionary<int,PagePair>();
        readonly List<int> wanted=new List<int>();
        readonly HashSet<int> failed=new HashSet<int>();
        internal int CachedRanges { get { return cache.Count; } }
        int Bar { get { return D(14); } }
        int Header { get { return IsSheet ? D(28) : 0; } }
        int LabelWidth { get { return IsSheet ? D(sheet.Height>99999 ? 62 : 48) : 0; } }
        int ViewW { get { return Math.Max(1,Width/2-LabelWidth-Bar); } }
        int ViewH { get { return Math.Max(1,Height-Header-Bar); } }
        int MaxX { get { return Math.Max(0,(IsSheet ? sheet.Width*CellW : docWidth)-ViewW); } }
        int MaxY { get { return Math.Max(0,(IsSheet ? sheet.Height*CellH : docHeight)-ViewH); } }
        internal void SuspendViewport(bool value)
        {
            paused=value;
            if (value) CancelRange();
            else if (book!=null) UpdateViewport();
        }
        void CancelRange()
        {
            // One pending read at most. Its finally block schedules the
            // latest visible range, even after multiple scrolls or a rebind.
            if (reading!=null && !reading.IsCancellationRequested) reading.Cancel();
        }
        void EmptyCache()
        {
            CancelRange();
            foreach (var pair in cache.Values) pair.Dispose();
            cache.Clear();failed.Clear();wanted.Clear();
        }
        void BindViewport(RenderSession owner,int n,bool ignore)
        {
            EmptyCache();
            book=owner;ignoreSpaces=ignore;
            primary=n;followScroll=false;Selection=null;AddressTarget=null;
        }
        internal void SelectSpaces(bool ignore)
        {
            if (ignoreSpaces==ignore) return;
            Rectangle dirty=OverlayBounds();
            ignoreSpaces=ignore;
            Pair=Pair.SelectMode(ignore);
            foreach (int n in new List<int>(cache.Keys)) cache[n]=cache[n].SelectMode(ignore);
            Selection=null;
            var next=OverlayBounds();
            if (!next.IsEmpty) dirty=dirty.IsEmpty ? next : Rectangle.Union(dirty,next);
            if (!dirty.IsEmpty) Invalidate(dirty);
        }

        internal void CloseViewport()
        {
            EmptyCache();
            ReleaseBackground();
            sheet=null;book=null;AddressTarget=null;
            barAxis=0;dragging=false;Capture=false;Cursor=Cursors.Default;
        }
        internal void ScrollToPosition(Point next,bool user)
        {
            if (book==null) return;
            next.X=Math.Min(MaxX,Math.Max(0,next.X));
            next.Y=Math.Min(MaxY,Math.Max(0,next.Y));
            if (user && next!=ScrollOffset) { followScroll=true;AddressTarget=null; }
            if (AddressTarget.HasValue && (AddressTarget.Value.X*CellW>=next.X+ViewW ||
                (AddressTarget.Value.X+1)*CellW<=next.X || AddressTarget.Value.Y*CellH>=next.Y+ViewH ||
                (AddressTarget.Value.Y+1)*CellH<=next.Y)) AddressTarget=null;
            ScrollOffset=next;
            UpdateViewport();
        }
        void UpdateViewport()
        {
            if (book==null) return;
            backgroundReady=false;
            Invalidate();
            if (PositionChanged!=null) PositionChanged();
            if (paused || !Visible || Width<2 || Height<2) return;
            int anchor=IsSheet ? VisibleSheetRanges() : VisiblePages();
            if (reading!=null && (!wanted.Contains(loading) || (anchor!=0 && loading!=anchor && anchor!=primary && !cache.ContainsKey(anchor)))) CancelRange();
            if (followScroll && anchor!=0 && anchor!=primary && cache.ContainsKey(anchor))
            {
                cache.Add(primary,Pair);
                Pair=cache[anchor];cache.Remove(anchor);
                primary=anchor;Selection=null;
                if (RangeChanged!=null) RangeChanged(anchor);
            }
            foreach (int n in new List<int>(cache.Keys))
                if (!wanted.Contains(n)) { cache[n].Dispose();cache.Remove(n); }
            failed.RemoveWhere(n=>!wanted.Contains(n));
            if (reading!=null) return;
            foreach (int n in wanted)
            {
                if (failed.Contains(n) || cache.ContainsKey(n)) continue;
                if (n==primary)
                {
                    var page=(Pair.Left??Pair.Right).Page;
                    if (page==null || Math.Max(page.Width,page.Height)>=1000/divisor) continue;
                }
                LoadRange(n);
                break;
            }
        }
        void BeginRanges(int scale)
        {
            if (scale!=divisor) { EmptyCache();divisor=scale; }
            wanted.Clear();
        }
        async void LoadRange(int n)
        {
            var source=reading=new CancellationTokenSource();
            loading=n;
            PagePair pair=null;
            try
            {
                pair=await book.DisplayRange(n,ignoreSpaces,divisor,source.Token);
                if (source.IsCancellationRequested || IsDisposed) return;
                // The user can switch modes while this range is in flight.
                pair=pair.SelectMode(ignoreSpaces);
                if (n==primary) { Pair.Dispose();Pair=pair; }
                else cache.Add(n,pair);
                pair=null;
            }
            catch (Exception ex)
            {
                if (!source.IsCancellationRequested && !IsDisposed)
                {
                    failed.Add(n);
                    if (RangeError!=null) RangeError(ex.GetBaseException().Message);
                }
            }
            finally
            {
                if (pair!=null) pair.Dispose();
                reading=null;loading=0;
                source.Dispose();
                if (!IsDisposed && book!=null) UpdateViewport();
            }
        }
        // Only navigation takes ownership. Background scans borrow the
        // current marks synchronously without touching bitmap ownership.
        internal PagePair TakeRange(int n)
        {
            PagePair pair;
            if (divisor!=1 || !cache.TryGetValue(n,out pair)) return null;
            cache.Remove(n);
            return pair;
        }
        internal PagePair VisiblePair(int n)
        {
            if (n==primary) return Pair;
            PagePair pair;
            return cache.TryGetValue(n,out pair) ? pair : null;
        }
    }
}
