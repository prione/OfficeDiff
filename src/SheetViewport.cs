using System;
using System.Drawing;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        internal bool IsSheet { get { return sheet!=null; } }
        internal Point? AddressTarget { get;private set; }
        SheetLayout sheet;
        internal int CellW { get { return Math.Max(1,(int)Math.Round(96*Zoom*Style.Scale)); } }
        internal int CellH { get { return Math.Max(1,(int)Math.Round(26*Zoom*Style.Scale)); } }
        int TileW { get { return CellW*Package.Columns; } }
        int TileH { get { return CellH*Package.Rows; } }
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
        internal void BindGrid(RenderSession owner,int n,bool ignore,Point? saved)
        {
            BindViewport(owner,n,ignore);
            sheet=owner.Layouts[owner.SheetIndex(n)];
            firstSide=owner.Swapped ? 1 : 0;
            var p=sheet.Origin(n);
            ScrollToPosition(saved??new Point(p.X*CellW,p.Y*CellH),false);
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
            BeginRanges(scale);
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
    }
}
