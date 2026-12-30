using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace OfficeDiff
{
    struct Glyph
    {
        public uint Code;
        public int Exact,Loose;
        public bool Matches(Glyph other) { return Code == other.Code; }
        public int Color;
        public RectangleF Area;
        public bool Blank { get { return Code == 0x200b || (Code <= 0xffff && Char.IsWhiteSpace((char)Code)); } }
    }

    sealed class CellLook
    {
        public static readonly CellLook Default=new CellLook();
        public Color Ink=Color.Black, Fill=Color.White;
        public bool Bold;
        public float Size=10;
        public string BorderKey="";
        public readonly Color[] Edges=new Color[4];
        public readonly int[] Widths=new int[4];
        public bool SameSurface(CellLook other)
        {
            return this==other || (Fill.ToArgb()==other.Fill.ToArgb() && BorderKey==other.BorderKey);
        }
    }

    sealed class GridCell
    {
        public CellLook Look=CellLook.Default;
        public string Picture;
        public string Value, Formula, AlignedFormula;
        public Color Color;
        public RectangleF Area;
        public string Key(bool ignore)
        {
            string text = AlignedFormula ?? Formula ?? Value;
            return ignore ? Diff.WithoutSpaces(text,Formula != null) : text;
        }
    }

    sealed class PageFrame : IDisposable
    {
        public string Label;
        public int FirstColumn, FirstRow, SourcePage;
        public Package.Tile Tile;
        public GridCell[] Cells;
        public Bitmap Page;
        public SurfacePool Pool;
        public Size LayerSize;
        Bitmap layer;
        public Bitmap Surface(int w,int h)
        {
            return Pool!=null ? Pool.Rent(w,h) : new Bitmap(w,h,PixelFormat.Format32bppRgb);
        }
        public Bitmap GraphicsLayer
        {
            get
            {
                if (layer==null)
                {
                    layer=Surface(LayerSize.Width,LayerSize.Height);
                    using (var g=Graphics.FromImage(layer)) g.Clear(Color.White);
                }
                return layer;
            }
        }
        // Equal vector commands can rasterize differently on the two surfaces.
        // Only skip the pixel pass when all graphic inputs are known to match.
        internal ScanPictures PendingPictures;
        internal void PaintPending()
        {
            if (PendingPictures!=null && PendingPictures.Any)
                using (var graphics=Graphics.FromImage(GraphicsLayer)) PendingPictures.Paint(graphics);
            PendingPictures=null;
        }
        public PageFrame Reference; // Only during the second draw of a mixed-format pair.
        public readonly List<RectangleF> Pictures = new List<RectangleF>();
        public readonly List<VectorMark> Vectors = new List<VectorMark>();
        public readonly List<Glyph> Letters = new List<Glyph>();
        public void ReleaseLayer()
        {
            if (layer!=null) { if (Pool!=null) Pool.Return(layer);else layer.Dispose();layer=null; }
        }
        public void Dispose()
        {
            ReleaseLayer();
            if (Page!=null) { if (Pool!=null) Pool.Return(Page);else Page.Dispose();Page=null; }
        }
    }

    struct VectorMark : IEquatable<VectorMark>
    {
        public RectangleF Bounds;
        public Color Fill, Stroke;
        public PointF[] Points;
        public bool Ellipse;

        public bool Equals(VectorMark other)
        {
            return Bounds == other.Bounds && Fill == other.Fill && Stroke == other.Stroke &&
                Ellipse == other.Ellipse && (Points == other.Points ||
                (Points != null && other.Points != null && Points.SequenceEqual(other.Points)));
        }
    }

    sealed class Marks
    {
        public readonly List<RectangleF> Text = new List<RectangleF>();
        public readonly List<RectangleF> Colors = new List<RectangleF>();
        public readonly List<RectangleF> Graphics = new List<RectangleF>();
        public readonly List<RectangleF> Formatting = new List<RectangleF>();
        public readonly List<RectangleF> Connections = new List<RectangleF>();
        public readonly Dictionary<Tuple<int,int>,Package.FlowNode> Wires = new Dictionary<Tuple<int,int>,Package.FlowNode>();
        public int[] PlainCount;
        public Dictionary<int,int>[] Tags;
        public void Tagged(int id,RectangleF area)
        {
            if (Tags==null) Tags=new[]{new Dictionary<int,int>(),new Dictionary<int,int>()};
            int type=id<0 ? 1 : 0;
            var boxes=type==0 ? Text : Colors;
            int n=boxes.Count,previous;
            if (n>0 && Tags[type].TryGetValue(n-1,out previous) && previous==id) Append(boxes,area);
            else boxes.Add(area);
            if (n!=boxes.Count) Tags[type].Add(n,id);
        }
        List<RectangleF>[] groups;
        public List<RectangleF>[] Groups { get { return groups??(groups=new[]{Text,Colors,Formatting,Graphics,Connections}); } }
        public bool Any { get { return Text.Count + Colors.Count + Formatting.Count + Graphics.Count + Connections.Count != 0; } }

        public static void Append(List<RectangleF> boxes, RectangleF area)
        {
            if (boxes.Count > 0)
            {
                var last = boxes[boxes.Count-1];
                if (Math.Abs(last.Bottom-area.Bottom) < 0.008f &&
                    area.Left >= last.Left - 0.002f && area.Left - last.Right < 0.009f)
                {
                    boxes[boxes.Count-1] = RectangleF.Union(last,area);
                    return;
                }
            }
            boxes.Add(area);
        }
    }

    sealed class PagePair : IDisposable
    {
        public PageFrame Left, Right;
        public Marks Before, After;
        public List<FlowEdit> FlowEdits;
        public bool Changed { get { return Left == null || Right == null || Before.Any || After.Any; } }

        // Both structural and drawing edits append to the same overlay.
        // Snapshot the ordinary marks before adding the first explicit edit.
        internal void BeginEdits()
        {
            if (FlowEdits!=null) return;
            FlowEdits=new List<FlowEdit>();
            Before.PlainCount=Before.Groups.Select(g=>g.Count).ToArray();
            After.PlainCount=After.Groups.Select(g=>g.Count).ToArray();
        }

        // Only ranges delivered to a viewport need two sets of marks.
        // The inactive set never owns page frames, image buffers or a session.
        PagePair alternate;
        bool ignoresSpaces;

        internal PagePair PrepareModes(bool ignore,bool provisional)
        {
            ignoresSpaces=ignore;
            var next=new PagePair { Left=Left,Right=Right,ignoresSpaces=!ignore };
            if (provisional || Left==null || Right==null)
            {
                next.Before=Before;next.After=After;
            }
            else next.Compare(!ignore,this);
            next.Left=next.Right=null;
            alternate=next;
            return this;
        }

        internal PagePair SelectMode(bool ignore)
        {
            if (ignore==ignoresSpaces) return this;
            var next=alternate;
            next.Left=Left;next.Right=Right;
            Left=Right=null;
            next.alternate=this;
            alternate=null;
            return next;
        }

        static void CopyPixels(Marks source,Marks target)
        {
            // Flow graphics follow the plain pixel marks and are regenerated
            // with the other structural edits so their indices remain valid.
            int count=source.PlainCount==null ? source.Graphics.Count : source.PlainCount[3];
            for (int i=0;i<count;i++) target.Graphics.Add(source.Graphics[i]);
        }

        public void Compare(bool ignore,PagePair rendered=null)
        {
            FlowEdits=null;
            Before = new Marks();
            After = new Marks();
            if (Left == null || Right == null)
            {
                if (Left!=null || Right!=null) (Left ?? Right).PaintPending();
                (Left == null ? After : Before).Graphics.Add(new RectangleF(0,0,1,1));
                return;
            }
            CompareText(Collect(Left,Before,ignore),Collect(Right,After,ignore));
            if (Left.Cells != null && Right.Cells != null)
                CompareCells(Left.Cells,Right.Cells,ignore,Before,After);
            if (rendered==null) CompareImages();
            else
            {
                CopyPixels(rendered.Before,Before);
                CopyPixels(rendered.After,After);
            }
            if (Left.Cells!=null && Right.Cells!=null) Package.CompareStructure(Left.Tile,Right.Tile,this);
            if (Left.Tile!=null && Right.Tile!=null)
                Package.CompareFlow(Left.Tile,Right.Tile,ignore,this);
        }

        void CompareImages()
        {
            bool pixels=Left.LayerSize!=Right.LayerSize || !Left.Vectors.SequenceEqual(Right.Vectors);
            if (!pixels && (Left.Pictures.Count!=0 || Right.Pictures.Count!=0))
                pixels=Left.PendingPictures==null || Right.PendingPictures==null ||
                    !Left.PendingPictures.SameAs(Right.PendingPictures);
            if (pixels)
            {
                Left.PaintPending();
                Right.PaintPending();
                CompareGraphics(Left.GraphicsLayer,Right.GraphicsLayer);
            }
        }

        // Used by both the interactive view and the paint-free search.
        internal static bool CompareCells(GridCell[] left,GridCell[] right,bool ignore,Marks before=null,Marks after=null)
        {
            if (left==right) return false;
            bool changed=false;
            for (int i=0;i<left.Length;i++)
            {
                var x=left[i];
                var y=right[i];
                if (x==null && y==null) continue;
                string oldValue=x==null ? "" : x.Key(ignore);
                string newValue=y==null ? "" : y.Key(ignore);
                bool text=oldValue!=newValue || (x!=null && x.Formula!=null)!=(y!=null && y.Formula!=null);
                // A spacing edit must not mask a simultaneous ink change in strict mode.
                bool color=oldValue.Length>0 && newValue.Length>0 && x.Color.ToArgb()!=y.Color.ToArgb() &&
                    (!text || (!ignore && x.Key(true)==y.Key(true)));
                bool format=!(x==null ? CellLook.Default : x.Look).SameSurface(y==null ? CellLook.Default : y.Look);
                if (!text && !color && !format) continue;
                if (before==null) return true;
                changed=true;
                if (text)
                {
                    if (x!=null) before.Text.Add(x.Area);
                    if (y!=null) after.Text.Add(y.Area);
                }
                if (color)
                {
                    before.Colors.Add(x.Area);
                    after.Colors.Add(y.Area);
                }
                if (format)
                {
                    var area=(x??y).Area;
                    before.Formatting.Add(area);
                    after.Formatting.Add(area);
                }
            }
            return changed;
        }

        static List<Glyph> Collect(PageFrame frame,Marks marks,bool ignore)
        {
            var plain=new List<Glyph>();
            foreach (var glyph in frame.Letters)
            {
                if (glyph.Exact==0 && glyph.Loose==0)
                {
                    if (!ignore || !glyph.Blank) plain.Add(glyph);
                    continue;
                }
                int id=ignore ? glyph.Loose : glyph.Exact;
                if (id!=0) marks.Tagged(id,glyph.Area);
            }
            return plain;
        }

        void Aligned(Glyph a, Glyph b)
        {
            if (!a.Blank && a.Color != b.Color)
            {
                Marks.Append(Before.Colors, a.Area);
                Marks.Append(After.Colors, b.Area);
            }
        }

        // Match Unicode characters independently of their new coordinates. A
        // bounded edit window avoids a quadratic table on long spreadsheet pages.
        void CompareText(List<Glyph> a, List<Glyph> b)
        {
            int i = 0, j = 0, m = a.Count, n = b.Count;
            while (i < m && j < n && a[i].Matches(b[j])) Aligned(a[i++],b[j++]);
            int end = m;
            while (m > i && n > j && a[m-1].Matches(b[n-1])) { m--; n--; }
            int suffix = m;
            while (i < m && j < n)
            {
                if (a[i].Matches(b[j])) { Aligned(a[i++],b[j++]); continue; }
                int rows = Math.Min(192,m-i), cols = Math.Min(192,n-j);
                var lcs = new int[rows+1,cols+1];
                for (int x = rows-1; x >= 0; x--)
                    for (int y = cols-1; y >= 0; y--)
                        lcs[x,y] = a[i+x].Matches(b[j+y]) ? 1+lcs[x+1,y+1] :
                            Math.Max(lcs[x+1,y],lcs[x,y+1]);
                int u = 0, v = 0;
                while (u < rows && v < cols && u+v < 192)
                {
                    if (a[i].Matches(b[j])) { Aligned(a[i++],b[j++]); u++; v++; }
                    else if (lcs[u+1,v] >= lcs[u,v+1]) { Marks.Append(Before.Text,a[i++].Area); u++; }
                    else { Marks.Append(After.Text,b[j++].Area); v++; }
                }
            }
            while (i < m) Marks.Append(Before.Text,a[i++].Area);
            while (j < n) Marks.Append(After.Text,b[j++].Area);
            for (int k = suffix; k < end; k++) Aligned(a[k],b[n+k-suffix]);
        }

        void CompareGraphics(Bitmap a, Bitmap b)
        {
            if (a.Size != b.Size)
            {
                Before.Graphics.Add(new RectangleF(0,0,1,1));
                After.Graphics.Add(new RectangleF(0,0,1,1));
                return;
            }
            var rect = new Rectangle(Point.Empty,a.Size);
            var left = a.LockBits(rect, ImageLockMode.ReadOnly,a.PixelFormat);
            try
            {
                var right = b.LockBits(rect,ImageLockMode.ReadOnly,b.PixelFormat);
                try
                {
                    int w = rect.Width, h = rect.Height;
                    const int tile = 12;
                    var changed = new bool[(w+tile-1)/tile,(h+tile-1)/tile];
                    int[] rowA = new int[w], rowB = new int[w];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(left.Scan0,y*left.Stride),rowA,0,w);
                        Marshal.Copy(IntPtr.Add(right.Scan0,y*right.Stride),rowB,0,w);
                        for (int x = 0; x < w; x++)
                            if (((rowA[x]^rowB[x]) & 0xffffff) != 0) changed[x/tile,y/tile] = true;
                    }
                    int nx = changed.GetLength(0), ny = changed.GetLength(1);
                    for (int y = 0; y < ny; y++)
                        for (int x = 0; x < nx; x++)
                        {
                            if (!changed[x,y]) continue;
                            int x2 = x+1, y2 = y+1;
                            while (x2 < nx && changed[x2,y]) x2++;
                            while (y2 < ny)
                            {
                                int col = x;
                                while (col < x2 && changed[col,y2]) col++;
                                if (col != x2) break;
                                for (col = x; col < x2; col++) changed[col,y2] = false;
                                y2++;
                            }
                            var area = RectangleF.FromLTRB((float)(x*tile)/w,(float)(y*tile)/h,
                                (float)Math.Min(w,x2*tile)/w,(float)Math.Min(h,y2*tile)/h);
                            Before.Graphics.Add(area);
                            After.Graphics.Add(area);
                            x = x2-1;
                        }
                }
                finally { b.UnlockBits(right); }
            }
            finally { a.UnlockBits(left); }
        }

        public void Dispose()
        {
            // A completed Task can outlive its consumer. Drop the document
            // graph even when the caller still holds that task's result.
            var left=Left;
            var right=Right;
            Left=Right=null;
            Before=After=null;alternate=null;
            FlowEdits=null;
            try { if (left!=null) left.Dispose(); }
            finally { if (right!=null) right.Dispose(); }
        }
    }
}
