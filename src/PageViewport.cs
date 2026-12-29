using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        bool continuous;
        int docWidth,docHeight,pageStep,oldViewW,oldViewH;
        double aspect;
        internal int PageStep { get { return pageStep; } }
        internal bool WidthAlreadyFits { get { return (ViewW-2*D(Inset))*aspect<=ViewH-2*D(Inset)+1; } }
        static double Ratio(PageFrame frame)
        {
            return frame==null ? 0 : (double)frame.Page.Height/frame.Page.Width;
        }
        internal void BindPages(RenderSession owner,int n,bool ignore,Point? saved)
        {
            EmptyCache();
            book=owner;ignoreSpaces=ignore;
            primary=n;followScroll=false;Selection=null;
            // Both Word readers paginate with the first section's page size.
            // Use the taller side as a common continuous scroll coordinate.
            continuous=owner.Kind=="Word";
            aspect=Math.Max(Ratio(Pair.Left),Ratio(Pair.Right));
            SizePages();
            var p=saved??new Point(0,continuous ? (n-1)*pageStep : 0);
            ScrollToPosition(p,false);
        }

        void SizePages()
        {
            int space=D(Inset)*2;
            int w=Math.Max(1,ViewW-space);
            double width=Zoom==0 ? Math.Min(w,Math.Max(1,ViewH-space)/aspect) : w*Zoom;
            docWidth=Math.Max(1,(int)Math.Round(width))+space;
            pageStep=Math.Max(1,(int)Math.Round(width*aspect))+space;
            docHeight=checked((continuous ? book.Pages : 1)*pageStep);
            oldViewW=ViewW;oldViewH=ViewH;
        }

        // Map the pointed position through the previous page rectangle so
        // margins and centering never turn into additional zoom offsets.
        internal void ZoomPages(float zoom,Point? pointer)
        {
            int pad=D(Inset);
            int x=pointer.HasValue ? pointer.Value.X%Math.Max(1,Width/2) : oldViewW/2;
            int y=pointer.HasValue ? pointer.Value.Y : oldViewH/2;
            int oldX=ScrollOffset.X+x-Math.Max(0,(oldViewW-docWidth)/2)-pad;
            int oldY=ScrollOffset.Y+y-Math.Max(0,(oldViewH-docHeight)/2);
            int page=continuous ? Math.Max(0,Math.Min(book.Pages-1,oldY/pageStep)) : 0;
            double fx=(double)oldX/(docWidth-2*pad);
            double fy=(double)(oldY-page*pageStep-pad)/(pageStep-2*pad);
            Zoom=zoom;
            SizePages();
            int left=(int)Math.Round(fx*(docWidth-2*pad))+pad-(pointer.HasValue ? x : ViewW/2);
            int top=(int)Math.Round(fy*(pageStep-2*pad))+page*pageStep+pad-(pointer.HasValue ? y : ViewH/2);
            ScrollToPosition(new Point(left,top),false);
        }
        Rectangle PageBounds(PageFrame frame,int n)
        {
            int pad=D(Inset);
            int width=docWidth-2*pad;
            int height=Math.Max(1,(int)Math.Round(width*Ratio(frame)));
            int x=pad+Math.Max(0,(ViewW-docWidth)/2);
            int y=(continuous ? (n-1)*pageStep : 0)+(pageStep-height)/2+Math.Max(0,(ViewH-docHeight)/2);
            return new Rectangle(x,y,width,height);
        }

        void RevealPage(Difference item)
        {
            followScroll=false;
            var frame=item.Left>=0 && Pair.Left!=null ? Pair.Left : Pair.Right??Pair.Left;
            var r=Area(PageBounds(frame,primary),item.Area);
            ScrollToPosition(new Point(r.X+(r.Width-ViewW)/2,r.Y+(r.Height-ViewH)/2),false);
        }

        int VisiblePages()
        {
            wanted.Clear();
            if (!continuous)
            {
                divisor=1;wanted.Add(primary);return primary;
            }
            int start=Math.Max(1,(ScrollOffset.Y-D(80))/pageStep+1);
            int end=Math.Min(book.Pages,(ScrollOffset.Y+ViewH+D(80))/pageStep+1);
            int anchor=Math.Min(book.Pages,(ScrollOffset.Y+ViewH/2)/pageStep+1);
            int scale=1;
            while (end-start+1>10*scale*scale) scale*=2;
            if (scale!=divisor) { EmptyCache();divisor=scale; }
            wanted.Add(anchor);
            for (int n=start;n<=end;n++) if (n!=anchor) wanted.Add(n);
            return anchor;
        }
        void PaintPages(Graphics g)
        {
            g.InterpolationMode=dragging ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            int start=continuous ? ScrollOffset.Y/pageStep+1 : primary;
            int end=continuous ? Math.Min(book.Pages,(ScrollOffset.Y+ViewH-1)/pageStep+1) : primary;
            using (var shadow=new SolidBrush(Color.FromArgb(26,Style.C(0x243354))))
            for (int i=0;i<2;i++)
            {
                int left=i*(Width/2);
                var clip=new Rectangle(left,0,i==0 ? Width/2-1 : ViewW,ViewH);
                if (clip.Width<=0) continue;
                for (int n=start;n<=end;n++)
                {
                    var pair=VisiblePair(n);
                    var frame=pair==null ? null : i==0 ? pair.Left : pair.Right;
                    var state=g.Save();
                    g.SetClip(clip,CombineMode.Intersect);
                    if (frame==null)
                    {
                        var row=clip;
                        if (continuous) { row.Y=(n-1)*pageStep-ScrollOffset.Y;row.Height=pageStep; }
                        string hint=pair!=null ? "該当するページがありません" :
                            failed.Contains(n) ? "読み込めません" : "読み込み中…";
                        Style.TextAt(g,hint,Rectangle.Intersect(clip,row),Style.Muted,14,false,1);
                    }
                    else
                    {
                        var page=PageBounds(frame,n);
                        page.Offset(left-ScrollOffset.X,-ScrollOffset.Y);
                        g.FillRectangle(shadow,page.X+1,page.Y+D(3),page.Width,page.Height);
                        g.DrawImage(frame.Page,page);
                        if (Highlight && pair.Changed)
                            PaintMarks(g,page,i,pair,frame,Selection!=null && Selection.Page==n ? Selection : null);
                    }
                    g.Restore(state);
                }
            }
        }
    }
}
