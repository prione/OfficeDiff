using System;
using System.Drawing;
using System.Windows.Forms;

namespace OfficeDiff
{
    // Only paint the visible section. Thousands of changes never create
    // thousands of child windows, even during an incremental search.
    sealed class ChangeList : Control
    {
        readonly VScrollBar scroll=new VScrollBar();
        readonly ToolTip tip=new ToolTip { AutoPopDelay=13000 };
        public readonly DifferenceStore Rows=new DifferenceStore();
        public Difference Selection;
        public string EmptyMessage="";
        public event Action<Difference> Jump;
        int hover=-1;
        int RowHeight { get { return Style.D(76); } }
        static int D(int n) { return Style.D(n); }
        int Capacity { get { return Math.Max(1,Height/RowHeight); } }

        public ChangeList()
        {
            DoubleBuffered=true;TabStop=true;
            SetStyle(ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
            Controls.Add(scroll);
            scroll.ValueChanged+=delegate { hover=-1;Invalidate(); };
            Resize+=delegate {
                UpdateRows(false);
                if (Selection!=null) Reveal(Selection);
            };
        }

        public void UpdateRows(bool reset)
        {
            scroll.SetBounds(Width-D(14),0,D(14),Height);
            scroll.Maximum=Math.Max(0,Rows.Count-1);
            scroll.LargeChange=Capacity;
            scroll.Visible=Rows.Count>Capacity;
            ScrollTo(reset ? 0 : scroll.Value);
            if (reset) hover=-1;
            Invalidate();
        }
        void ScrollTo(int row)
        {
            scroll.Value=Math.Max(0,Math.Min(Rows.Count-Capacity,row));
        }
        public void Reveal(Difference item)
        {
            Selection=item;
            int pos=Rows.IndexOf(item);
            // Navigation can discover a new page before the next list refresh.
            if (pos>scroll.Maximum) UpdateRows(false);
            if (pos>=0 && (pos<scroll.Value || pos>=scroll.Value+Capacity)) ScrollTo(pos-Capacity/2);
            Invalidate();
        }
        protected override void OnMouseWheel(MouseEventArgs e) { ScrollTo(scroll.Value-e.Delta/40); }
        protected override void OnMouseLeave(EventArgs e) { hover=-1;Invalidate();base.OnMouseLeave(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int pos=e.Y/RowHeight+scroll.Value;
            if (pos<0 || pos>=Rows.Count) pos=-1;
            if (hover==pos) return;
            hover=pos;
            Cursor=pos<0 ? Cursors.Default : Cursors.Hand;
            tip.SetToolTip(this,pos<0 ? "" : Rows[pos].Location+"   "+Rows[pos].Detail);
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int pos=e.Y/RowHeight+scroll.Value;
            if (e.Button==MouseButtons.Left && pos>=0 && pos<Rows.Count && Jump!=null) Jump(Rows[pos]);
        }
        protected override bool IsInputKey(Keys key)
        { return key==Keys.Up || key==Keys.Down || base.IsInputKey(key); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode!=Keys.Up && e.KeyCode!=Keys.Down) return;
            int pos=Rows.IndexOf(Selection);
            pos=pos<0 ? scroll.Value : pos+(e.KeyCode==Keys.Down ? 1 : -1);
            if (pos>=0 && pos<Rows.Count && Jump!=null) Jump(Rows[pos]);
            e.Handled=true;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            Style.Quality(g);g.Clear(Style.Paper);
            int w=Width-(scroll.Visible ? scroll.Width : 0);
            if (Rows.Count==0)
                Style.TextAt(g,EmptyMessage,new Rectangle(0,D(22),w,D(40)),Style.Muted,13,false,1);
            for (int i=scroll.Value,y=0;i<Rows.Count && y<Height;i++,y+=RowHeight)
            {
                var row=Rows[i];
                bool active=row.SameTarget(Selection);
                var rect=new Rectangle(D(8),y+D(3),w-D(16),RowHeight-D(5));
                if (active || hover==i) Style.Box(g,rect,9,active ? Style.Pale : Style.Canvas,active ? Style.Mix(0xb6b5ff,0x6863d1) : Style.Line);
                else Style.Rule(g,D(18),y+RowHeight-1,w-D(18),y+RowHeight-1);
                Style.Box(g,new Rectangle(D(19),y+D(20),D(8),D(8)),2,Style.Mark(row.Type));
                Style.TextAt(g,Difference.Labels[row.Category],new Rectangle(D(32),y+D(9),D(83),D(28)),Style.Muted,12,true);
                Style.TextAt(g,row.Location,new Rectangle(D(113),y+D(9),w-D(130),D(28)),active ? Style.Accent : Style.Muted,12,false,2);
                Style.TextAt(g,row.Detail,new Rectangle(D(18),y+D(29),w-D(34),D(42)),active ? Style.Accent : Style.Ink,13,true,wrap:true);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Rows.Dispose();tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
