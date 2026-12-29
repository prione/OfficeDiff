using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        // One document position for both panes. The small 12 x 32 work units
        // are private to the renderer, not boundaries for input or navigation.
        SheetLayout sheet;
        RenderSession book;
        int primary,firstSide,divisor=1,loading;
        bool ignoreSpaces,paused,followScroll;
        Point dragOrigin;
        internal Point? AddressTarget { get;private set; }
        internal Point ScrollOffset { get;private set; }
        internal bool IsSheet { get { return sheet!=null; } }
        internal bool LoadingRange { get { return reading!=null; } }
        internal event Action<int> RangeChanged;
        internal event Action PositionChanged;
        internal event Action<string> RangeError;
        CancellationTokenSource reading;
        readonly Dictionary<int,PagePair> cache=new Dictionary<int,PagePair>();
        readonly List<int> wanted=new List<int>();
        readonly HashSet<int> failed=new HashSet<int>();
        internal int CachedRanges { get { return cache.Count; } }
        internal int CellW { get { return Math.Max(1,(int)Math.Round(96*Zoom*Style.Scale)); } }
        internal int CellH { get { return Math.Max(1,(int)Math.Round(26*Zoom*Style.Scale)); } }
        int Bar { get { return D(14); } }
        int Header { get { return IsSheet ? D(28) : 0; } }
        int LabelWidth { get { return IsSheet ? D(sheet.Height>99999 ? 62 : 48) : 0; } }
        int ViewW { get { return Math.Max(1,Width/2-LabelWidth-Bar); } }
        int ViewH { get { return Math.Max(1,Height-Header-Bar); } }
        int TileW { get { return CellW*Package.Columns; } }
        int TileH { get { return CellH*Package.Rows; } }
        int MaxX { get { return Math.Max(0,(IsSheet ? sheet.Width*CellW : docWidth)-ViewW); } }
        int MaxY { get { return Math.Max(0,(IsSheet ? sheet.Height*CellH : docHeight)-ViewH); } }
        int AddressSide { get { return sheet.Present[1-firstSide] ? 1-firstSide : firstSide; } }
        internal Point FirstCell { get { return new Point(ScrollOffset.X/CellW,ScrollOffset.Y/CellH); } }
        internal Point LastCell { get { return new Point(Math.Min(sheet.Width-1,(ScrollOffset.X+ViewW-1)/CellW),
            Math.Min(sheet.Height-1,(ScrollOffset.Y+ViewH-1)/CellH)); } }
        internal string Address(Point p)
        {
            int x=sheet.Column(AddressSide,p.X),y=sheet.Row(AddressSide,p.Y);
            if (x<0) x=sheet.Column(1-AddressSide,p.X);
            if (y<0) y=sheet.Row(1-AddressSide,p.Y);
            return x<0 || y<0 ? "—" : Package.Column(x+1)+(y+1);
        }
        internal void SuspendViewport(bool value)
        {
            paused=value;
            if (value) CancelRange();
            else if (book!=null) UpdateViewport();
        }
        void CancelRange()
        {
            if (reading!=null) reading.Cancel();
            reading=null;loading=0;
        }
        void EmptyCache()
        {
            CancelRange();
            foreach (var pair in cache.Values) pair.Dispose();
            cache.Clear();failed.Clear();wanted.Clear();
        }
        internal void CloseViewport()
        {
            EmptyCache();
            sheet=null;book=null;AddressTarget=null;
            barAxis=0;dragging=false;Capture=false;Cursor=Cursors.Default;
        }
        internal void BindGrid(RenderSession owner,int n,bool ignore,Point? saved)
        {
            EmptyCache();
            book=owner;
            sheet=owner.Layouts[owner.SheetIndex(n)];
            firstSide=owner.Swapped ? 1 : 0;
            ignoreSpaces=ignore;
            primary=n;followScroll=false;Selection=null;
            if (Pair.Left!=null) Pair.Left.ReleaseLayer();
            if (Pair.Right!=null) Pair.Right.ReleaseLayer();
            var p=sheet.Origin(n);
            ScrollToPosition(saved??new Point(p.X*CellW,p.Y*CellH),false);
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
        int VisibleSheetRanges()
        {
            // Include a narrow perimeter so a wheel step usually lands in cache.
            // Work depends on visible area, not on distance from the origin.
            int x0=Math.Max(0,ScrollOffset.X-CellW)/TileW;
            int x1=Math.Min(sheet.Width*CellW-1,ScrollOffset.X+ViewW+CellW-1)/TileW;
            int y0=Math.Max(0,ScrollOffset.Y-CellH*3)/TileH;
            int y1=Math.Min(sheet.Height*CellH-1,ScrollOffset.Y+ViewH+CellH*3-1)/TileH;
            int possible=(2+(ViewW+2*CellW-1)/TileW)*(2+(ViewH+6*CellH-1)/TileH);
            int scale=1;
            while (possible>10*scale*scale) scale*=2;
            if (scale!=divisor) { EmptyCache();divisor=scale; }
            wanted.Clear();
            int anchor=sheet.Number(FirstCell.X,FirstCell.Y);
            if (anchor!=0) wanted.Add(anchor);
            for (int pass=0;pass<2;pass++)
                for (int y=y0;y<=y1;y++)
                    for (int x=x0;x<=x1;x++)
                    {
                        bool visible=(x+1)*TileW>ScrollOffset.X && x*TileW<ScrollOffset.X+ViewW &&
                            (y+1)*TileH>ScrollOffset.Y && y*TileH<ScrollOffset.Y+ViewH;
                        if (visible!=(pass==0)) continue;
                        int n=sheet.Number(x*Package.Columns,y*Package.Rows);
                        if (n!=0 && n!=anchor)
                        {
                            wanted.Add(n);
                            if (visible && anchor==0) anchor=n;
                        }
                    }
            return anchor;
        }
        async void LoadRange(int n)
        {
            var source=reading=new CancellationTokenSource();
            loading=n;
            PagePair pair=null;
            try
            {
                pair=await book.DisplayRange(n,ignoreSpaces,divisor,source.Token);
                if (source!=reading || IsDisposed) return;
                if (n==primary) { Pair.Dispose();Pair=pair; }
                else cache.Add(n,pair);
                pair=null;
            }
            catch (Exception ex)
            {
                if (source==reading && !IsDisposed)
                {
                    failed.Add(n);
                    if (RangeError!=null) RangeError(ex.GetBaseException().Message);
                }
            }
            finally
            {
                if (pair!=null) pair.Dispose();
                source.Dispose();
                if (source==reading && !IsDisposed)
                {
                    reading=null;loading=0;
                    UpdateViewport();
                }
            }
        }
        PagePair VisiblePair(int n)
        {
            if (n==primary) return Pair;
            PagePair pair;
            return cache.TryGetValue(n,out pair) ? pair : null;
        }
        internal bool GoToCell(string text)
        {
            Point cell;
            if (!IsSheet || !sheet.Address(text,AddressSide,out cell)) return false;
            followScroll=true;AddressTarget=cell;
            ScrollToPosition(new Point(cell.X*CellW,cell.Y*CellH),false);
            return true;
        }
        void RevealCell(Difference item)
        {
            if (item==null) { Invalidate();return; }
            followScroll=false;AddressTarget=null;
            var p=sheet.Origin(item.Page);
            var a=item.Area;
            double cx=((a.Left+a.Width/2)*(Package.Gutter+Package.Columns*Package.CellWidth)-Package.Gutter)/Package.CellWidth;
            double cy=((a.Top+a.Height/2)*(Package.Top+Package.Rows*Package.CellHeight)-Package.Top)/Package.CellHeight;
            ScrollToPosition(new Point((int)Math.Round((p.X+cx)*CellW)-ViewW/2,
                (int)Math.Round((p.Y+cy)*CellH)-ViewH/2),false);
        }

        internal void ZoomSheet(float factor,Point? pointer)
        {
            int x=ViewW/2,y=ViewH/2;
            if (pointer.HasValue)
            {
                Point p=pointer.Value;
                x=Math.Max(0,Math.Min(ViewW,p.X-(p.X>=Width/2 ? Width/2 : 0)-LabelWidth));
                y=Math.Max(0,Math.Min(ViewH,p.Y-Header));
            }
            double col=(ScrollOffset.X+x)/(double)CellW,row=(ScrollOffset.Y+y)/(double)CellH;
            Zoom=factor;
            ScrollToPosition(new Point((int)Math.Round(col*CellW)-x,(int)Math.Round(row*CellH)-y),false);
        }
        internal Point? WheelAnchor;
        internal void WheelAt(Point at,int delta,Keys keys)
        {
            if ((keys&Keys.Control)!=0)
            {
                WheelAnchor=at;
                try { if (ZoomStep!=null) ZoomStep(Math.Sign(delta)); }
                finally { WheelAnchor=null; }
                return;
            }
            bool across=(keys&Keys.Shift)!=0;
            int distance=IsSheet ? (across ? CellW : 3*CellH) : D(72);
            int amount=(int)Math.Round(distance*delta/120.0);
            if (!IsSheet && !continuous && !across && MaxY==0 && MaxX==0 && delta!=0)
            {
                if (TurnPage!=null) TurnPage(-Math.Sign(delta));
                return;
            }
            ScrollToPosition(new Point(ScrollOffset.X-(across ? amount : 0),ScrollOffset.Y-(across ? 0 : amount)),true);
        }
        internal bool PanKey(Keys key)
        {
            if (book==null) return false;
            int x=ScrollOffset.X,y=ScrollOffset.Y;
            int dx=IsSheet ? CellW : D(40),dy=IsSheet ? CellH : D(40);
            switch (key)
            {
                case Keys.Left:x-=dx;break;
                case Keys.Right:x+=dx;break;
                case Keys.Up:y-=dy;break;
                case Keys.Down:y+=dy;break;
                case Keys.PageUp:y-=Math.Max(dy,ViewH-dy);break;
                case Keys.PageDown:y+=Math.Max(dy,ViewH-dy);break;
                case Keys.Home:x=0;break;
                case Keys.Control|Keys.Home:x=y=0;break;
                case Keys.Control|Keys.End:
                    x=IsSheet ? (sheet.End.X+1)*CellW-ViewW : MaxX;
                    y=IsSheet ? (sheet.End.Y+1)*CellH-ViewH : MaxY;
                    break;
                default:return false;
            }
            ScrollToPosition(new Point(x,y),true);
            return true;
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg==0x020E && book!=null) // WM_MOUSEHWHEEL
            {
                WheelAt(Point.Empty,-(short)(m.WParam.ToInt64()>>16),Keys.Shift);return;
            }
            base.WndProc(ref m);
        }
        int barAxis,grab;
        Rectangle Track(int axis)
        {
            return axis==1 ? new Rectangle(LabelWidth,Height-Bar,Math.Max(1,Width-Bar-LabelWidth),Bar) :
                new Rectangle(Width-Bar,Header,Bar,ViewH);
        }
        Rectangle Thumb(int axis)
        {
            var r=Track(axis);
            bool horiz=axis==1;
            int length=horiz ? r.Width : r.Height,view=horiz ? ViewW : ViewH,max=horiz ? MaxX : MaxY;
            int size=Math.Min(length,Math.Max(D(32),(int)((long)length*view/(max+view))));
            int offset=horiz ? ScrollOffset.X : ScrollOffset.Y;
            int pos=max==0 ? 0 : (int)Math.Round((length-size)*(double)offset/max);
            return horiz ? new Rectangle(r.X+pos,r.Y,size,r.Height) : new Rectangle(r.X,r.Y+pos,r.Width,size);
        }
        bool PressBar(Point at)
        {
            for (int axis=1;axis<=2;axis++)
            {
                if (!Track(axis).Contains(at)) continue;
                var thumb=Thumb(axis);
                if (thumb.Contains(at))
                {
                    barAxis=axis;grab=axis==1 ? at.X-thumb.X : at.Y-thumb.Y;Capture=true;
                }
                else if (axis==1)
                    ScrollToPosition(new Point(ScrollOffset.X+(at.X<thumb.X ? -ViewW : ViewW),ScrollOffset.Y),true);
                else PanKey(at.Y<thumb.Y ? Keys.PageUp : Keys.PageDown);
                return true;
            }
            return false;
        }
        void DragBar(Point at)
        {
            var track=Track(barAxis);
            var thumb=Thumb(barAxis);
            bool x=barAxis==1;
            int space=x ? track.Width-thumb.Width : track.Height-thumb.Height;
            if (space<=0) return;
            double ratio=Math.Max(0,Math.Min(1,((x ? at.X-track.X : at.Y-track.Y)-grab)/(double)space));
            ScrollToPosition(x ? new Point((int)Math.Round(ratio*MaxX),ScrollOffset.Y) :
                new Point(ScrollOffset.X,(int)Math.Round(ratio*MaxY)),true);
        }
    }
}
