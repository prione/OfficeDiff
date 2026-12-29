using System;
using System.Drawing;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        Point dragOrigin;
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
