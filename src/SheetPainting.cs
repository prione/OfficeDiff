using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        void PaintSheet(Graphics g)
        {
            g.Clear(Style.Canvas);
            g.InterpolationMode=InterpolationMode.Bilinear;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            var first=FirstCell;
            var last=LastCell;
            for (int i=0;i<2;i++)
            {
                int side=i^firstSide;
                int left=i*(Width/2);
                int origin=left+LabelWidth;
                var body=new Rectangle(origin,Header,Width/2-LabelWidth-(i==0 ? 1 : Bar),ViewH);
                if (body.Width<1) continue;
                var state=g.Save();
                g.SetClip(body,CombineMode.Intersect);
                if (sheet.Present[side])
                {
                    for (int y=first.Y/Package.Rows;y<=last.Y/Package.Rows;y++)
                        for (int x=first.X/Package.Columns;x<=last.X/Package.Columns;x++)
                        {
                            var dest=new Rectangle(origin+x*TileW-ScrollOffset.X,Header+y*TileH-ScrollOffset.Y,TileW,TileH);
                            int n=sheet.Number(x*Package.Columns,y*Package.Rows);
                            PaintRange(g,i,n,dest);
                        }
                    if (AddressTarget.HasValue)
                    {
                        var pos=AddressTarget.Value;
                        using (var pen=new Pen(Style.Primary,D(2)))
                            g.DrawRectangle(pen,origin+pos.X*CellW-ScrollOffset.X+1,Header+pos.Y*CellH-ScrollOffset.Y+1,
                                CellW-2,CellH-2);
                    }
                }
                else Style.TextAt(g,"該当するシートがありません",body,Style.Muted,14,false,1);
                g.Restore(state);
                var head=g.Save();
                g.SetClip(new Rectangle(origin,0,body.Width,Header),CombineMode.Intersect);
                for (int c=first.X;c<=last.X;c++)
                {
                    int x=origin+c*CellW-ScrollOffset.X,actual=sheet.Column(side,c);
                    Style.Rule(g,x,0,x,Header);
                    Style.TextAt(g,actual<0 ? "—" : Package.Column(actual+1),new Rectangle(x,0,CellW,Header),Style.Muted,12,true,1);
                }
                g.Restore(head);
                head=g.Save();
                g.SetClip(new Rectangle(left,Header,LabelWidth,ViewH),CombineMode.Intersect);
                for (int r=first.Y;r<=last.Y;r++)
                {
                    int y=Header+r*CellH-ScrollOffset.Y,actual=sheet.Row(side,r);
                    Style.Rule(g,left,y,origin,y);
                    Style.TextAt(g,actual<0 ? "—" : (actual+1).ToString(),new Rectangle(left,y,LabelWidth,CellH),
                        Style.Muted,CellH<D(18) ? 9 : 11,false,1);
                }
                g.Restore(head);
                Style.Rule(g,origin-1,0,origin-1,Height-Bar);
                using (var b=new SolidBrush(Style.Mix(0xbac6db,0x627394)))
                    g.FillPolygon(b,new[]{new Point(origin-D(17),Header-D(6)),new Point(origin-D(6),Header-D(6)),new Point(origin-D(6),Header-D(17))});
            }
        }
        void PaintBars(Graphics g)
        {
            Style.Rule(g,Width/2,0,Width/2,Height-Bar);
            if (IsSheet) Style.Rule(g,0,Header-1,Width,Header-1);
            Style.Rule(g,0,Height-Bar,Width,Height-Bar);
            Style.Rule(g,Width-Bar,Header,Width-Bar,Height-Bar);
            for (int axis=1;axis<=2;axis++)
            {
                if ((axis==1 ? MaxX : MaxY)==0) continue;
                var thumb=Thumb(axis);
                thumb.Inflate(-D(3),-D(3));
                Style.Box(g,thumb,4,barAxis==axis ? Style.Primary : Style.Mix(0xb4c1d6,0x566781));
            }
        }

        void PaintRange(Graphics g,int i,int n,Rectangle dest)
        {
            var pair=VisiblePair(n);
            var frame=pair==null ? null : i==0 ? pair.Left : pair.Right;
            if (frame==null)
            {
                // Sparse gaps are navigable, including completely empty tile rows.
                var clip=Rectangle.Intersect(dest,Rectangle.Ceiling(g.ClipBounds));
                g.FillRectangle(Brushes.White,clip);
                using (var line=new Pen(Color.Gainsboro))
                {
                    for (int x=dest.X;x<dest.Right;x+=CellW) g.DrawLine(line,x,dest.Top,x,dest.Bottom);
                    for (int y=dest.Y;y<dest.Bottom;y+=CellH) g.DrawLine(line,dest.Left,y,dest.Right,y);
                }
                if (n!=0 && pair==null)
                    Style.TextAt(g,failed.Contains(n) ? "読み込めません" : "読み込み中…",clip,Color.SlateGray,12,false,1);
                return;
            }
            // Only the cell rectangle is composited. Its neighbours share an
            // integer edge even when the zoom or the monitor DPI is fractional.
            int dx=(int)Math.Round((double)Package.Gutter*CellW/Package.CellWidth);
            int dy=(int)Math.Round((double)Package.Top*CellH/Package.CellHeight);
            var page=Rectangle.FromLTRB(dest.X-dx,dest.Y-dy,dest.Right,dest.Bottom);
            var state=g.Save();
            g.SetClip(dest,CombineMode.Intersect);
            if (frame.Page==null || (frame.Tile.Drawings==null && frame.Tile.Index.Merges==null &&
                frame.Pictures.Count==0 && !Array.Exists(frame.Cells,c=>c!=null && c.Picture!=null)))
                PaintCells(g,frame.Cells,dest);
            else g.DrawImage(frame.Page,page);
            if (Highlight && pair.Changed)
                PaintMarks(g,page,i,pair,frame,Selection!=null && Selection.Page==n ? Selection : null);
            g.Restore(state);
        }
    }
}

namespace OfficeDiff
{
    sealed partial class Spread
    {
        // Plain ranges use the original cell data at the requested zoom.
        // Avoid scaling small raster glyphs and allocating offscreen bitmaps.
        void PaintCells(Graphics g,GridCell[] cells,Rectangle dest)
        {
            int w=CellW,h=CellH;
            var clip=Rectangle.Intersect(dest,Rectangle.Ceiling(g.ClipBounds));
            if (clip.Width<=0 || clip.Height<=0) return;
            int start=(clip.Top-dest.Y)/h,end=Math.Min(Package.Rows,(clip.Bottom-dest.Y+h-1)/h);
            g.FillRectangle(Brushes.White,clip);
            g.SmoothingMode=SmoothingMode.None;
            using (var line=new Pen(Color.FromArgb(220,226,232)))
            {
                for (int y=start;y<end;y++)
                    for (int x=0;x<Package.Columns;x++)
                    {
                        int left=dest.Left+x*w,top=dest.Top+y*h;
                        if (left>=clip.Right || left+w<=clip.Left) continue;
                        var cell=cells[y*Package.Columns+x];
                        if (cell!=null && cell.Look.Fill.ToArgb()!=Color.White.ToArgb())
                            using (var fill=new SolidBrush(cell.Look.Fill)) g.FillRectangle(fill,left,top,w,h);
                        g.DrawLine(line,left,top,left+w,top);
                        g.DrawLine(line,left,top,left,top+h);
                    }
            }
            using (var format=new StringFormat(StringFormatFlags.NoWrap) { LineAlignment=StringAlignment.Center,Trimming=StringTrimming.None })
            for (int y=start;y<end;y++)
                for (int x=0;x<Package.Columns;x++)
                {
                    var cell=cells[y*Package.Columns+x];
                    if (cell==null) continue;
                    int left=dest.Left+x*w,top=dest.Top+y*h;
                    if (left>=clip.Right) break;
                    var look=cell.Look;
                    if (look.BorderKey!="")
                        for (int edge=0;edge<4;edge++)
                        {
                            if (look.Widths[edge]==0) continue;
                            using (var pen=new Pen(look.Edges[edge],Math.Max(1,look.Widths[edge]*(float)w/Package.CellWidth)))
                            {
                                if (edge==0) g.DrawLine(pen,left,top,left,top+h);
                                if (edge==1) g.DrawLine(pen,left,top,left+w,top);
                                if (edge==2) g.DrawLine(pen,left+w-1,top,left+w-1,top+h);
                                if (edge==3) g.DrawLine(pen,left,top+h-1,left+w,top+h-1);
                            }
                        }
                    if (String.IsNullOrEmpty(cell.Value)) continue;
                    int right=x+1;
                    while (right<Package.Columns && cells[y*Package.Columns+right]==null) right++;
                    if (dest.Left+right*w<=clip.Left) continue;
                    int size=Math.Max(6,Math.Min(56,(int)Math.Round(look.Size*Zoom*4/3)));
                    var rect=new Rectangle(left+D(2),top,(right-x)*w-D(4),h);
                    using (var brush=new SolidBrush(cell.Color))
                        lock (Style.TextGate) g.DrawString(cell.Value,Style.Face(size,look.Bold),brush,rect,format);
                }
            g.SmoothingMode=SmoothingMode.AntiAlias;
        }
    }
}
