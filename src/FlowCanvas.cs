using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Node=OfficeDiff.Package.FlowNode;

namespace OfficeDiff
{
    sealed partial class QuickCanvas
    {
        static float ArrowSize(string key)
        {
            return key=="sm" ? .7f : key=="lg" ? 1.45f : 1;
        }

        static void ArrowEnd(Graphics g,PointF[] points,bool first,string style,Color color,float width)
        {
            if (style=="none" || points.Length<2) return;
            var parts=style.Split('/');
            int i=first ? 0 : points.Length-1;
            var tip=points[i];
            do { i+=first ? 1 : -1; }
            while (i>0 && i<points.Length-1 && points[i]==tip);
            float dx=tip.X-points[i].X,dy=tip.Y-points[i].Y;
            float length=(float)Math.Sqrt(dx*dx+dy*dy);
            if (length<.001f) return;
            float size=Math.Max(6,width*3.5f),len=size*ArrowSize(parts[2]),half=size*ArrowSize(parts[1])*.5f;
            dx/=length;dy/=length;
            var left=P(tip.X-dx*len-dy*half,tip.Y-dy*len+dx*half);
            var right=P(tip.X-dx*len+dy*half,tip.Y-dy*len-dx*half);
            using (var brush=new SolidBrush(color))
                switch (parts[0])
                {
                    case "oval": g.FillEllipse(brush,tip.X-half,tip.Y-half,2*half,2*half);break;
                    case "diamond": g.FillPolygon(brush,new[]{tip,left,P(tip.X-2*dx*len,tip.Y-2*dy*len),right});break;
                    case "arrow":
                        using (var pen=new Pen(color,width)) g.DrawLines(pen,new[]{left,tip,right});
                        break;
                    case "stealth":
                        g.FillPolygon(brush,new[]{tip,left,P(tip.X-.6f*dx*len,tip.Y-.6f*dy*len),right});break;
                    default: g.FillPolygon(brush,new[]{tip,left,right});break;
                }
        }

        static void SetLine(Pen pen,Node s)
        {
            pen.LineJoin=s.LineStyle.EndsWith("/round") ? LineJoin.Round :
                s.LineStyle.EndsWith("/bevel") ? LineJoin.Bevel : LineJoin.Miter;
            if (s.LineStyle.Contains("/rnd/")) pen.StartCap=pen.EndCap=LineCap.Round;
            if (s.LineStyle.Contains("/sq/")) pen.StartCap=pen.EndCap=LineCap.Square;
            if (s.LineStyle.StartsWith("dbl/")) pen.CompoundArray=new[]{0f,.33f,.67f,1f};
            switch (s.Dash)
            {
                case "solid": return;
                case "dot": case "sysDot": pen.DashStyle=DashStyle.Dot;break;
                case "dashDot": case "sysDashDot": pen.DashStyle=DashStyle.DashDot;break;
                case "lgDashDotDot": case "sysDashDotDot": pen.DashStyle=DashStyle.DashDotDot;break;
                case "lgDash": pen.DashPattern=new[]{8f,3f};break;
                case "lgDashDot": pen.DashPattern=new[]{8f,3f,1f,3f};break;
                default:
                    pen.DashStyle=DashStyle.Dash;
                    if (s.Dash.StartsWith("custom/"))
                    {
                        string[] parts=s.Dash.Substring(7).Split('/',':');
                        if (parts.Length>128 || parts.Length%2!=0) break;
                        var values=new float[parts.Length];
                        for (int i=0;i<parts.Length;i++)
                        {
                            int value;
                            if (!Int32.TryParse(parts[i],out value)) return;
                            values[i]=Math.Max(.1f,value/100000f);
                        }
                        pen.DashPattern=values;
                    }
                    break;
            }
        }

        void FlowText(Node s)
        {
            if (s.Text.Length==0 || s.W<1 || s.H<1) return;
            float pad=Math.Min(4,Math.Min(s.W,s.H)*.1f);
            var box=s.TextBox.IsEmpty ? new RectangleF(pad,pad,s.W-2*pad,s.H-2*pad) : s.TextBox;
            if (!s.DisplayLabel.IsEmpty) box=s.DisplayLabel;
            // Text is upright inside a horizontally/vertically flipped shape.
            if (s.FlipX || s.FlipY)
            {
                text.TranslateTransform(s.FlipX ? s.W : 0,s.FlipY ? s.H : 0);
                text.ScaleTransform(s.FlipX ? -1 : 1,s.FlipY ? -1 : 1);
            }
            string family=Environment.OSVersion.Platform==PlatformID.Win32NT ? "Yu Gothic UI" : "Noto Sans CJK JP";
            using (var layout=new StringFormat { Alignment=s.Horizontal,LineAlignment=s.Vertical,Trimming=StringTrimming.EllipsisCharacter })
            {
                Package.FlowRun first=null;
                foreach (var run in s.Runs) if (run.Size>0) { first=run; break; }
                if (first==null) return;
                string value=s.Text.Length>2048 ? s.Text.Substring(0,2048) : s.Text;
                using (var font=new Font(family,first.Size,first.Bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel))
                using (var brush=new SolidBrush(first.Ink))
                {
                    text.DrawString(value,font,brush,box,layout);
                    // Repaint colored runs in the same measured layout, keeping
                    // line breaks and centering consistent with the first pass.
                    int offset=0;
                    foreach (var run in s.Runs)
                    {
                        if (offset>=value.Length) break;
                        int len=Math.Min(run.Text.Length,value.Length-offset);
                        if (run.Size>0 && run.Ink.ToArgb()!=first.Ink.ToArgb())
                        {
                            layout.SetMeasurableCharacterRanges(new[]{new CharacterRange(offset,len)});
                            using (var clip=text.MeasureCharacterRanges(value,font,box,layout)[0])
                            using (var ink=new SolidBrush(run.Ink))
                            {
                                var saved=text.Save();
                                text.SetClip(clip,CombineMode.Intersect);
                                text.DrawString(value,font,ink,box,layout);
                                text.Restore(saved);
                            }
                        }
                        offset+=len;
                    }
                }
            }
        }

        // Render only on the visible page. FlowDiff compares the original
        // attributes, so anti-aliasing and picture pixels never mix with shapes.
        public void Flow(Node s,float x,float y)
        {
            var m=s.World;
            var saved=text.Save();
            try
            {
                if (frame.Tile==null || frame.Tile.PageSize.IsEmpty)
                    text.SetClip(new RectangleF(Package.Gutter*scale,Package.Top*scale,Width*scale,Height*scale));
                using (var matrix=new Matrix((float)m.A*scale,(float)m.B*scale,(float)m.C*scale,(float)m.D*scale,
                    (float)(m.X+x)*scale,(float)(m.Y+y)*scale))
                {
                    if (!matrix.IsInvertible) return;
                    text.Transform=matrix;
                }
                text.SmoothingMode=SmoothingMode.AntiAlias;
                int count=s.Paths==null ? 1 : s.Paths.Count;
                for (int i=0;i<count;i++)
                using (var path=new GraphicsPath())
                {
                    var contour=s.Paths==null ? null : s.Paths[i];
                    if (contour==null) Outline(path,s);
                    else foreach (var line in contour.Figures)
                    {
                        path.StartFigure();path.AddLines(line);
                        if (line[0]==line[line.Length-1]) path.CloseFigure();
                    }
                    if (path.PointCount>0 && (contour==null || contour.Fill!="none") && !IsWire(s) && (s.Fill.A>0 || s.EndFill.A>0))
                    {
                        using (Brush brush=s.EndFill.IsEmpty || s.W<1 || s.H<1 ? (Brush)new SolidBrush(s.Fill) :
                            new LinearGradientBrush(new RectangleF(0,0,s.W,s.H),s.Fill,s.EndFill,s.GradientAngle))
                            text.FillPath(brush,path);
                        if (contour!=null && contour.Fill!="norm")
                        {
                            bool dark=contour.Fill.StartsWith("darken",StringComparison.Ordinal);
                            int alpha=contour.Fill.EndsWith("Less",StringComparison.Ordinal) ? 45 : 90;
                            using(var tint=new SolidBrush(Color.FromArgb(alpha,dark ? Color.Black : Color.White))) text.FillPath(tint,path);
                        }
                    }
                    if (path.PointCount>0 && s.Stroke.A>0 && (contour==null || contour.Stroke))
                    {
                        using (var pen=new Pen(s.Stroke,s.Weight))
                        {
                            SetLine(pen,s);
                            text.DrawPath(pen,path);
                            if (s.W>0 && s.H>0) Interior(text,pen,s);
                        }
                        if (s.Head!="none" || s.Tail!="none")
                        {
                            var points=path.PathPoints;
                            ArrowEnd(text,points,true,s.Head,s.Stroke,s.Weight);
                            ArrowEnd(text,points,false,s.Tail,s.Stroke,s.Weight);
                        }
                    }
                }
                lock (Style.CanvasGate) FlowText(s);
            }
            finally { text.Restore(saved); }
        }
    }
}
