using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace OfficeDiff
{
    // Direct OOXML drawing surface. Coordinates are in points, independent of DPI.
    sealed partial class QuickCanvas : IDisposable
    {
        // Pixels on the comparison surface (long edge 1000), independent of UI zoom.
        const int Tolerance = 2;
        readonly PageFrame frame, reference;
        readonly Graphics text;
        Graphics layer;
        Package.PicturePainter painter;
        Graphics art { get { return layer??(layer=Graphics.FromImage(frame.GraphicsLayer)); } }
        readonly Dictionary<int,Font> fonts = new Dictionary<int,Font>();
        readonly StringFormat format;
        readonly float scale;
        public readonly float Width, Height;

        public QuickCanvas(PageFrame frame, float width, float height)
        {
            if (width < 50 || height < 50 || width > 5000 || height > 5000)
                throw new ArgumentOutOfRangeException();
            this.frame = frame;
            Width = width;
            Height = height;
            scale = 1000f / Math.Max(width,height);
            int w = (int)Math.Round(width*scale), h = (int)Math.Round(height*scale);
            frame.Page = frame.Surface(w,h);
            // Never adjust the visible page. Different units in binary files can
            // round the short edge by a pixel and invalidate an entire pixel pass.
            if (frame.Reference != null && Near(w,frame.Reference.Page.Width) && Near(h,frame.Reference.Page.Height))
            {
                reference = frame.Reference;
                w = reference.Page.Width;
                h = reference.Page.Height;
            }
            frame.LayerSize = new Size(w,h);
            text = Graphics.FromImage(frame.Page);
            text.Clear(Color.White);
            text.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            format = StringFormat.GenericTypographic;
            format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        }

        static bool Near(float a,float b) { return Math.Abs(a-b) <= Tolerance; }

        static bool Near(RectangleF a,RectangleF b)
        {
            return Near(a.Left,b.Left) && Near(a.Top,b.Top) && Near(a.Right,b.Right) &&
                Near(a.Bottom,b.Bottom) && Near(a.Width,b.Width) && Near(a.Height,b.Height);
        }

        static bool Near(PointF[] a,PointF[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i=0; i<a.Length; i++)
                if (!Near(a[i].X,b[i].X) || !Near(a[i].Y,b[i].Y)) return false;
            return true;
        }

        // Pair commands by drawing order within each kind. Only borrow nearby
        // geometry: colors and the actual image pixels always come from this file.
        VectorMark Record(VectorMark mark)
        {
            int index = frame.Vectors.Count;
            if (reference != null && index < reference.Vectors.Count)
            {
                var other = reference.Vectors[index];
                if (mark.Ellipse == other.Ellipse && Near(mark.Bounds,other.Bounds) && Near(mark.Points,other.Points))
                {
                    mark.Bounds = other.Bounds;
                    mark.Points = other.Points;
                }
            }
            frame.Vectors.Add(mark);
            return mark;
        }

        public void Box(RectangleF area,Color fill,bool border,bool decoration = false)
        {
            var bounds = new RectangleF(area.X*scale,area.Y*scale,area.Width*scale,area.Height*scale);
            // An opaque or translucent box after an image must cover it.
            // Flush before painting the box and preserve pixel comparison.
            if (!decoration && frame.PendingPictures!=null && frame.PendingPictures.Any)
            {
                frame.PendingPictures.Paint(art);
                frame.PendingPictures=null;
            }
            var comparison = decoration ? bounds : Record(new VectorMark { Bounds=bounds, Fill=fill,
                Stroke=border ? Color.Gainsboro : Color.Transparent }).Bounds;
            using (var brush = new SolidBrush(fill))
                foreach (var g in decoration ? new[] { text } : new[] { text, art })
                {
                    var r = g == text ? bounds : comparison;
                    g.FillRectangle(brush,r);
                    if (border) g.DrawRectangle(Pens.Gainsboro,r.X,r.Y,r.Width,r.Height);
                }
        }

        // Worksheet borders are compared by cell address and style. Do not put
        // their rasterized edges into the picture comparison bitmap.
        public void Border(RectangleF cell,int edge,Color color,float width)
        {
            float x=cell.Left*scale,y=cell.Top*scale,r=cell.Right*scale,b=cell.Bottom*scale;
            using (var pen=new Pen(color,width*scale))
            {
                if (edge==0) text.DrawLine(pen,x,y,x,b);
                if (edge==1) text.DrawLine(pen,x,y,r,y);
                if (edge==2) text.DrawLine(pen,r,y,r,b);
                if (edge==3) text.DrawLine(pen,x,b,r,b);
            }
        }

        public void Path(PointF[] points, Color stroke, Color fill, bool ellipse, RectangleF rect)
        {
            for (int i=0; i<points.Length; i++)
                points[i]=new PointF(points[i].X*scale,points[i].Y*scale);
            var bounds = new RectangleF(rect.X*scale,rect.Y*scale,rect.Width*scale,rect.Height*scale);
            // DrawDiagram registers paths with CompareFlow, including
            // the original strokes, fills and the local contour points.
            using (var pen = new Pen(stroke,Math.Max(1,scale)))
            using (var brush = new SolidBrush(fill))
            {
                if (ellipse)
                {
                    if (fill.A>0) text.FillEllipse(brush,bounds);
                    if (stroke.A>0) text.DrawEllipse(pen,bounds);
                }
                else
                {
                    if (fill.A>0 && points.Length>2) text.FillPolygon(brush,points);
                    if (stroke.A>0) text.DrawLines(pen,points);
                }
            }
        }

        RectangleF PictureBounds(RectangleF area,out RectangleF visible,RectangleF? aligned)
        {
            visible=new RectangleF(area.X*scale,area.Y*scale,area.Width*scale,area.Height*scale);
            int index=frame.Pictures.Count;
            frame.Pictures.Add(visible);
            if (aligned.HasValue)
            {
                var r=aligned.Value;
                return new RectangleF(r.X*scale,r.Y*scale,r.Width*scale,r.Height*scale);
            }
            return reference!=null && index<reference.Pictures.Count &&
                Near(visible,reference.Pictures[index]) ? reference.Pictures[index] : visible;
        }

        internal void PlacePicture(Package owner,Package.PictureSource source,RectangleF area,RectangleF? aligned=null)
        {
            if (frame.PendingPictures==null)
            {
                if (painter==null) painter=new Package.PicturePainter();
                painter.Paint(owner,source,image=>Picture(image,area,aligned));
                return;
            }
            RectangleF visible;
            frame.PendingPictures.Add(source,PictureBounds(area,out visible,aligned));
        }

        public void Picture(Image image, RectangleF area,RectangleF? aligned=null)
        {
            RectangleF visible;
            var comparison=PictureBounds(area,out visible,aligned);
            art.DrawImage(image,comparison);
            text.DrawImage(image,visible);
        }

        public float Run(string value,float x,float y,float right,float size,bool bold,Color color,bool track = true,int skipStart=0,int skipEnd=0,int[] exact=null,int[] loose=null)
        {
            if (String.IsNullOrEmpty(value) || y >= Height) return 0;
            // Controls retain one logical glyph even when the text renderer
            // collapses their bounds or draws no ink for them.
            if (value=="\t" || value=="\n")
            {
                float advance=size*(value=="\t" ? 2.24f : .56f);
                if (track && skipStart==0 && skipEnd==0)
                    frame.Letters.Add(new Glyph { Code=value[0],Color=color.ToArgb() & 0xffffff,
                        Exact=exact==null ? 0 : exact[0], Loose=loose==null ? 0 : loose[0],
                        Area=new RectangleF(Math.Max(0,Math.Min(x,right-advance))/Width,y/Height,
                            advance/Width,size*1.3f/Height) });
                return advance;
            }
            if (x>=right) return 0;
            lock (Style.CanvasGate) return DrawRun(value,x,y,right,size,bold,color,track,skipStart,skipEnd,exact,loose);
        }

        float DrawRun(string value,float x,float y,float right,float size,bool bold,Color color,bool track,int skipStart,int skipEnd,int[] exact,int[] loose)
        {
            if (frame.Letters.Count > 4800) throw new NotSupportedException();
            float px = Math.Min(144,Math.Max(6,size*scale));
            int key = (int)(px*10)*(bold ? -1 : 1);
            Font font;
            if (!fonts.TryGetValue(key,out font))
            {
                string family = Environment.OSVersion.Platform == PlatformID.Win32NT ? "Yu Gothic UI" : "Noto Sans CJK JP";
                font = new Font(family,px,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel);
                fonts.Add(key,font);
            }
            if (value.Length > 512) value = value.Substring(0,512);
            float start = x*scale, cursor = start;
            float end = right*scale;
            var state = text.Save();
            try
            {
                text.SetClip(new RectangleF(start,y*scale,end-start,px*2));
                using (var brush = new SolidBrush(color))
                {
                    if (!track)
                    {
                        text.DrawString(value,font,brush,start,y*scale,format);
                        return 0;
                    }
                    // Measure in runs to preserve real glyph spacing and kerning.
                    for (int i = 0; i < value.Length && cursor < end; )
                    {
                        int len = Math.Min(32,value.Length-i);
                        if (i+len < value.Length && Char.IsHighSurrogate(value[i+len-1])) len--;
                        string run = value.Substring(i,len);
                        var ranges = new CharacterRange[len];
                        for (int k = 0; k < len; k++) ranges[k] = new CharacterRange(k,1);
                        format.SetMeasurableCharacterRanges(ranges);
                        var rect = new RectangleF(cursor,y*scale,10000,px*3);
                        text.DrawString(run,font,brush,rect,format);
                        var regions = text.MeasureCharacterRanges(run,font,rect,format);
                        try
                        {
                            for (int k = 0; k < regions.Length; k++)
                            {
                                var box = regions[k].GetBounds(text);
                                if (box.Left >= end) break;
                                if (i+k<skipStart || i+k>=value.Length-skipEnd) { cursor=Math.Max(cursor,box.Right);continue; }
                                int strict=exact==null ? 0 : exact[i+k],relaxed=loose==null ? 0 : loose[i+k];
                                if ((exact==null && loose==null) || strict!=0 || relaxed!=0)
                                    frame.Letters.Add(new Glyph { Exact=strict,Loose=relaxed,Code = run[k], Color = color.ToArgb() & 0xffffff,
                                    Area = new RectangleF(box.X/frame.Page.Width,box.Y/frame.Page.Height,
                                    box.Width/frame.Page.Width,box.Height/frame.Page.Height) });
                                cursor = Math.Max(cursor,box.Right);
                            }
                        }
                        finally { foreach (var region in regions) region.Dispose(); }
                        i += len;
                    }
                }
            }
            finally { text.Restore(state); }
            return (cursor-start)/scale;
        }

        public void Dispose()
        {
            if (painter!=null) painter.Dispose();
            text.Dispose();
            if (layer!=null) layer.Dispose();
            format.Dispose();
            lock (Style.CanvasGate) foreach (var f in fonts.Values) f.Dispose();
        }
    }
}
