using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace OfficeDiff
{
    sealed partial class Spread
    {
        // One opaque backing surface per live viewport. No document or
        // PagePair references survive a release, even via the overlay list.
        const long MaxBackgroundPixels=3L*1024*1024;
        Bitmap background;
        bool backgroundReady,backgroundDark;
        struct Placement
        {
            public int Side,Number;
            public Rectangle Page,Clip;
        }
        readonly List<Placement> placements=new List<Placement>();

        void RegisterOverlay(int side,int n,Rectangle page,Rectangle clip)
        {
            placements.Add(new Placement {Side=side,Number=n,Page=page,Clip=clip});
        }

        Rectangle OverlayBounds()
        {
            if (!Highlight) return Rectangle.Empty;
            if (!backgroundReady) return ClientRectangle;
            var result=Rectangle.Empty;
            foreach (var slot in placements)
            {
                var pair=VisiblePair(slot.Number);
                if (pair==null) continue;
                var marks=slot.Side==0 ? pair.Before : pair.After;
                // A routed connector may extend beyond its shape's bounds.
                if (marks.Wires.Count!=0) return ClientRectangle;
                foreach (var group in marks.Groups)
                    foreach (var area in group)
                    {
                        var rect=Area(slot.Page,area);
                        rect.Inflate(D(8),D(8));
                        rect.Intersect(slot.Clip);
                        if (rect.Width>0 && rect.Height>0)
                            result=result.IsEmpty ? rect : Rectangle.Union(result,rect);
                    }
            }
            return result;
        }

        void ReleaseBackground()
        {
            backgroundReady=false;
            placements.Clear();
            if (background!=null) { background.Dispose();background=null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseBackground();
            base.Dispose(disposing);
        }

        void Compose(Graphics g)
        {
            placements.Clear();
            Style.Quality(g);
            g.Clear(Style.Well);
            if (IsSheet) PaintSheet(g);
            else PaintPages(g);
        }

        void PaintBackgroundAndMarks(Graphics g)
        {
            if (background!=null && background.Size!=ClientSize) ReleaseBackground();
            if (Width<1 || Height<1) return;
            if (background==null && (long)Width*Height<=MaxBackgroundPixels)
                background=new Bitmap(Width,Height,PixelFormat.Format32bppPArgb);
            if (background==null) Compose(g);
            else
            {
                if (!backgroundReady || backgroundDark!=Style.Dark)
                {
                    using (var target=Graphics.FromImage(background)) Compose(target);
                    backgroundDark=Style.Dark;
                    backgroundReady=true;
                }
                g.DrawImageUnscaled(background,0,0);
            }
            if (!Highlight) return;
            foreach (var slot in placements)
            {
                var pair=VisiblePair(slot.Number);
                if (pair==null || !pair.Changed) continue;
                var frame=slot.Side==0 ? pair.Left : pair.Right;
                if (frame==null) continue;
                var state=g.Save();
                g.SetClip(slot.Clip,CombineMode.Intersect);
                PaintMarks(g,slot.Page,slot.Side,pair,frame,
                    Selection!=null && Selection.Page==slot.Number ? Selection : null);
                g.Restore(state);
            }
        }
    }
}
