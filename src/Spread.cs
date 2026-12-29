
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class Spread : Control
    {
        const int Inset=8;
        public PagePair Pair;
        public Difference Selection;
        public bool Highlight=true;
        public float Zoom;
        public event Action<int> ZoomStep;
        internal event Action<int> TurnPage;
        Point start;
        bool dragging;
        static int D(int n) { return Style.D(n); }
        public Spread()
        {
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
            Resize+=delegate { if (IsSheet) ScrollToPosition(ScrollOffset,false); else if (book!=null) ZoomPages(Zoom,null); };
        }
        public void Reveal(Difference selected)
        {
            Selection=selected;
            if (IsSheet) RevealCell(selected);
            else if (book!=null && selected!=null) RevealPage(selected);
            else Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button!=MouseButtons.Left || Pair==null) return;
            Focus();
            if (book!=null && PressBar(e.Location)) return;
            dragOrigin=ScrollOffset;
            dragging=true;Capture=true;start=e.Location;
            Cursor=Cursors.SizeAll;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        { dragging=false;barAxis=0; Capture=false; Cursor=Cursors.Default; }
        protected override void OnMouseCaptureChanged(EventArgs e)
        { base.OnMouseCaptureChanged(e); if (!Capture) { dragging=false;barAxis=0;Cursor=Cursors.Default; } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (book!=null && barAxis!=0) { DragBar(e.Location);return; }
            if (dragging && Pair!=null)
            {
                ScrollToPosition(new Point(dragOrigin.X+start.X-e.X,dragOrigin.Y+start.Y-e.Y),true);
            }
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (book!=null) WheelAt(e.Location,e.Delta,ModifierKeys);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            Style.Quality(g);g.Clear(Style.Well);
            if (Pair==null || book==null) return;
            if (IsSheet) PaintSheet(g);
            else PaintPages(g);
            PaintBars(g);
        }
        static void PaintMarks(Graphics g,Rectangle page,int i,PagePair pair,PageFrame frame,Difference selected)
        {
            g.SetClip(page,CombineMode.Intersect);
            var marks=i==0 ? pair.Before : pair.After;
            var groups=marks.Groups;
            int target=selected==null ? -1 : i==0 ? selected.Left : selected.Right;
            for (int type=0;type<groups.Length;type++)
            {
                if (groups[type].Count==0) continue;
                Color color=Style.Mark(type,i);
                using (var fill=new SolidBrush(Color.FromArgb(42,color)))
                using (var pen=new Pen(color,Math.Max(1,Style.Scale*1.4f)))
                    for (int k=0;k<groups[type].Count;k++)
                    {
                        if (selected!=null && type==selected.Type && target==k) continue;
                        if (DrawWire(g,page,frame,marks,type,k,color,false)) continue;
                        var box=Area(page,groups[type][k]);
                        g.FillRectangle(fill,box);
                        g.DrawRectangle(pen,box);
                    }
            }
            if (target>=0 && target<groups[selected.Type].Count &&
                !DrawWire(g,page,frame,marks,selected.Type,target,Style.Primary,true))
            {
                var box=Area(page,groups[selected.Type][target]);
                using (var b=new SolidBrush(Color.FromArgb(61,Style.Mark(selected.Type,i)))) g.FillRectangle(b,box);
                using (var p=new Pen(Color.FromArgb(68,Style.Primary),D(7))) g.DrawRectangle(p,box);
                using (var p=new Pen(Style.Primary,D(2))) g.DrawRectangle(p,box);
            }
        }
        static bool DrawWire(Graphics g,Rectangle page,PageFrame frame,Marks marks,int kind,int index,Color color,bool active)
        {
            Package.FlowNode node;
            if (marks.Wires.Count==0 || !marks.Wires.TryGetValue(Tuple.Create(kind,index),out node)) return false;
            var points=QuickCanvas.Trace(node,frame);
            if (points==null || points.Length<2) return false;
            for (int j=0;j<points.Length;j++)
                points[j]=new PointF(page.X+points[j].X*page.Width,page.Y+points[j].Y*page.Height);
            using (var p=new Pen(Color.FromArgb(active ? 160 : 104,color),D(active ? 9 : 6))
                { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round }) g.DrawLines(p,points);
            return true;
        }
        static Rectangle Area(Rectangle page,RectangleF r)
        {
            return new Rectangle(page.X+(int)Math.Round(r.X*page.Width),page.Y+(int)Math.Round(r.Y*page.Height),
                Math.Max(3,(int)Math.Round(r.Width*page.Width)),Math.Max(3,(int)Math.Round(r.Height*page.Height)));
        }
    }
}
