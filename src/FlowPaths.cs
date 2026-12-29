using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Node=OfficeDiff.Package.FlowNode;

namespace OfficeDiff
{
    sealed partial class QuickCanvas
    {
        static PointF P(float x,float y) { return new PointF(x,y); }

        static void RoundBox(GraphicsPath path,float w,float h,float r)
        {
            float d=Math.Min(Math.Min(w,h),2*r);
            if (d<=0) { path.AddRectangle(new RectangleF(0,0,w,h)); return; }
            path.AddArc(0,0,d,d,180,90);
            path.AddArc(w-d,0,d,d,270,90);
            path.AddArc(w-d,h-d,d,d,0,90);
            path.AddArc(0,h-d,d,d,90,90);
            path.CloseFigure();
        }

        // Anchor positions use the viewer's grid. Resolve links after the whole
        // part was read (a connector may precede either of its targets).
        static PointF Site(Node line,bool start,out bool? vertical)
        {
            vertical=null;
            var fallback=start ? P(0,0) : P(line.W,line.H);
            var node=line.Target(start ? line.Start : line.End);
            int index;
            if (node==null || node.Connector || !Int32.TryParse(start ? line.StartSite : line.EndSite,out index) ||
                index<0) return fallback;
            bool round=node.Kind=="ellipse" || node.Kind=="flowChartConnector";
            bool custom=node.Sites!=null && index<node.Sites.Length;
            if (!custom && index>(round ? 7 : 3)) return fallback;
            double a=index*Math.PI/(round ? 4 : 2);
            var target=custom ? node.World.Map(node.Sites[index].X,node.Sites[index].Y) : node.World.Map(node.W*(1-Math.Sin(a))*.5,node.H*(1-Math.Cos(a))*.5);
            var m=line.World;
            double det=m.A*m.D-m.B*m.C;
            if (Math.Abs(det)<1e-10) return fallback;
            double dx=target.X-m.X,dy=target.Y-m.Y;
            var pt=P((float)((m.D*dx-m.C*dy)/det),(float)((m.A*dy-m.B*dx)/det));
            if (!(Math.Abs(pt.X)<1e8 && Math.Abs(pt.Y)<1e8)) return fallback;
            double nx=-Math.Sin(a),ny=-Math.Cos(a);
            if (custom) { nx=node.Sites[index].X-node.W/2;ny=node.Sites[index].Y-node.H/2; }
            double vx=node.World.A*nx+node.World.C*ny,vy=node.World.B*nx+node.World.D*ny;
            vertical=Math.Abs(m.A*vy-m.B*vx)>Math.Abs(m.D*vx-m.C*vy);
            return pt;
        }

        internal static void ResolveWire(Package.SheetDrawing drawing)
        {
            var n=drawing.Shape;
            if (n==null || !IsWire(n) || n.Paths!=null || n.Kind=="lineInv") return;
            bool? head,tail;
            var start=Site(n,true,out head);
            var end=Site(n,false,out tail);
            bool elbow=n.Kind.StartsWith("bentConnector",StringComparison.Ordinal) ||
                n.Kind.StartsWith("curvedConnector",StringComparison.Ordinal);
            int count=elbow ? n.Kind[n.Kind.Length-1]-'0' : 1;
            bool vertical=head??(tail.HasValue ? (count%2==1 ? tail.Value : !tail.Value) : false);
            if (vertical) { start=P(start.Y,start.X); end=P(end.Y,end.X); }
            float x=start.X,y=start.Y,w=end.X-x,h=end.Y-y;
            float a=x+w*n.Adjust[0],b=y+h*n.Adjust[1],c=x+w*n.Adjust[2];
            var points=count==1 ? new[]{start,end} : count==2 ? new[]{start,P(end.X,y),end} :
                count==4 ? new[]{start,P(a,y),P(a,b),P(end.X,b),end} :
                count==5 ? new[]{start,P(a,y),P(a,b),P(c,b),P(c,end.Y),end} :
                new[]{start,P(a,y),P(a,end.Y),end};
            float left=float.MaxValue,top=float.MaxValue,right=float.MinValue,bottom=float.MinValue;
            for (int i=0;i<points.Length;i++)
            {
                if (vertical) points[i]=P(points[i].Y,points[i].X);
                var p=n.World.Map(points[i].X,points[i].Y);
                left=Math.Min(left,p.X); right=Math.Max(right,p.X);
                top=Math.Min(top,p.Y); bottom=Math.Max(bottom,p.Y);
            }
            if (!(Math.Abs(left)<1e8 && Math.Abs(top)<1e8 && Math.Abs(right)<1e8 && Math.Abs(bottom)<1e8))
                throw new NotSupportedException("接続線の座標が範囲外です。");
            n.Route=points;
            drawing.Bounds=n.Bounds=new RectangleF(left,top,Math.Max(1,right-left),Math.Max(1,bottom-top));
        }

        static void Wire(GraphicsPath path,Node n)
        {
            var points=n.Route;
            var start=points[0]; var end=points[points.Length-1];
            bool curved=n.Kind.StartsWith("curvedConnector",StringComparison.Ordinal);
            if (!curved) { path.AddLines(points); return; }
            // Cubic segments tangent to the incoming/outgoing legs of each bend.
            var prev=start;
            for (int i=1;i<points.Length-1;i++)
            {
                var corner=points[i]; var next=points[i+1];
                var to=i==points.Length-2 ? end : P((corner.X+next.X)/2,(corner.Y+next.Y)/2);
                path.AddBezier(prev,P((prev.X+2*corner.X)/3,(prev.Y+2*corner.Y)/3),
                    P((to.X+2*corner.X)/3,(to.Y+2*corner.Y)/3),to);
                prev=to;
            }
        }

        // The overlay follows the actual path, not all the cells in its bounds.
        internal static PointF[] Trace(Node s,PageFrame frame)
        {
            if (s.Route==null) return null;
            using (var path=new GraphicsPath())
            {
                Wire(path,s);
                path.Flatten(null,.6f);
                var trace=new System.Collections.Generic.List<PointF>();
                foreach (var p in path.PathPoints)
                {
                    var v=s.World.Map(p.X,p.Y);
                    if (frame.Tile!=null && !frame.Tile.PageSize.IsEmpty)
                    {
                        trace.Add(P(v.X/frame.Tile.PageSize.Width,v.Y/frame.Tile.PageSize.Height));
                        continue;
                    }
                    float x=(v.X+Package.Gutter-frame.FirstColumn*Package.CellWidth)/(Package.Gutter+Package.Columns*Package.CellWidth);
                    float y=(v.Y+Package.Top-frame.FirstRow*Package.CellHeight)/(Package.Top+Package.Rows*Package.CellHeight);
                    trace.Add(P(x,y));
                }
                return trace.ToArray();
            }
        }

        static bool IsWire(Node s)
        {
            return s.Connector || s.Kind=="line" || s.Kind=="lineInv" || s.Kind.Contains("Connector") &&
                !s.Kind.StartsWith("flowChart",StringComparison.Ordinal);
        }

        static void Outline(GraphicsPath path,Node s)
        {
            float w=s.W,h=s.H,x=w/2,y=h/2,k=Math.Min(w,h)/6;
            if (s.Kind=="lineInv") { path.AddLine(0,h,w,0);return; }
            if (IsWire(s)) { Wire(path,s);return; }
            if (w<=0 || h<=0) return;
            switch (s.Kind)
            {
                case "ellipse": case "flowChartConnector": case "flowChartOr": case "flowChartSummingJunction":
                    path.AddEllipse(0,0,w,h);break;
                case "flowChartTerminator": RoundBox(path,w,h,3*k);break;
                case "roundRect": case "round2SameRect": case "flowChartAlternateProcess":
                    RoundBox(path,w,h,s.Geometry=="" ? k : Math.Min(w,h)*s.Adjust[0]);break;
                case "diamond": case "flowChartDecision":
                    path.AddPolygon(new[]{P(x,0),P(w,y),P(x,h),P(0,y)});break;
                case "flowChartInputOutput": case "parallelogram":
                    path.AddPolygon(new[]{P(w/5,0),P(w,0),P(w*.8f,h),P(0,h)});break;
                case "rtTriangle": path.AddPolygon(new[]{P(0,0),P(w,h),P(0,h)}); break;
                case "octagon": path.AddPolygon(new[]{P(k,0),P(w-k,0),P(w,k),P(w,h-k),P(w-k,h),P(k,h),P(0,h-k),P(0,k)});break;
                case "chevron":path.AddPolygon(new[]{P(0,0),P(w*.76f,0),P(w,y),P(w*.76f,h),P(0,h),P(w*.24f,y)});break;
                case "pyramidBand":
                    path.AddPolygon(new[]{P(w*s.Taper,0),P(w*(1-s.Taper),0),P(w,h),P(0,h)});break;
                case "flowChartManualInput":
                    path.AddPolygon(new[]{P(0,h/5),P(w,0),P(w,h),P(0,h)});break;
                case "flowChartManualOperation": case "trapezoid":
                    path.AddPolygon(new[]{P(0,0),P(w,0),P(w*.8f,h),P(w/5,h)});break;
                case "flowChartPreparation": case "hexagon":
                    path.AddPolygon(new[]{P(0,y),P(w/6,0),P(w*5/6,0),P(w,y),P(w*5/6,h),P(w/6,h)});break;
                case "flowChartOffpageConnector": case "flowChartOffPageConnector": case "homePlate":
                    path.AddPolygon(new[]{P(0,0),P(w,0),P(w,h*.75f),P(x,h),P(0,h*.75f)});break;
                case "flowChartMerge": path.AddPolygon(new[]{P(0,0),P(w,0),P(x,h)});break;
                case "flowChartExtract": case "triangle": path.AddPolygon(new[]{P(x,0),P(w,h),P(0,h)});break;
                case "flowChartDocument": case "flowChartMultidocument":
                    path.AddLines(new[]{P(0,h*.88f),P(0,0),P(w,0),P(w,h*.8f)});
                    path.AddBezier(w,h*.8f,w*.7f,h*.45f,w*.45f,h*1.24f,0,h*.88f);
                    path.CloseFigure();break;
                case "flowChartMagneticDisk": case "flowChartOnlineStorage": case "can":
                    path.AddArc(0,0,w,h/3,180,180);path.AddArc(0,h*2/3,w,h/3,0,180);path.CloseFigure();break;
                case "flowChartDelay":
                    path.AddLine(0,0,x,0);path.AddArc(0,0,w,h,-90,180);path.AddLine(x,h,0,h);path.CloseFigure();break;
                case "flowChartDisplay":
                    path.AddLines(new[]{P(0,y),P(w*.15f,0),P(w*.85f,0)});
                    path.AddArc(w*.7f,0,w*.3f,h,-90,180);path.AddLine(w*.85f,h,w*.15f,h);path.CloseFigure();break;
                case "flowChartPunchedCard":
                    path.AddPolygon(new[]{P(k,0),P(w,0),P(w,h),P(0,h),P(0,k)});break;
                case "flowChartPunchedTape":
                    path.AddBezier(0,k,w/3,-k,2*w/3,3*k,w,k);
                    path.AddBezier(w,h-k,2*w/3,h+k,w/3,h-3*k,0,h-k);path.CloseFigure();break;
                case "flowChartSort":
                    path.AddPolygon(new[]{P(x,0),P(w,y),P(x,h),P(0,y)});break;
                case "flowChartCollate":
                    path.AddPolygon(new[]{P(0,0),P(w,0),P(0,h),P(w,h)});break;
                case "rightArrow": case "leftArrow": case "upArrow": case "downArrow": case "leftRightArrow":
                    var points=s.Kind=="leftRightArrow" ?
                        new[]{P(0,.5f),P(.24f,0),P(.24f,.25f),P(.76f,.25f),P(.76f,0),P(1,.5f),P(.76f,1),P(.76f,.75f),P(.24f,.75f),P(.24f,1)} :
                        new[]{P(0,.25f),P(.65f,.25f),P(.65f,0),P(1,.5f),P(.65f,1),P(.65f,.75f),P(0,.75f)};
                    for (int i=0;i<points.Length;i++)
                    {
                        float u=points[i].X,v=points[i].Y;
                        if (s.Kind=="leftArrow" || s.Kind=="upArrow") u=1-u;
                        points[i]=s.Kind=="upArrow" || s.Kind=="downArrow" ? P(v*w,u*h) : P(u*w,v*h);
                    }
                    path.AddPolygon(points);break;
                default: path.AddRectangle(new RectangleF(0,0,w,h));break;
            }
        }

        static void Interior(Graphics g,Pen pen,Node s)
        {
            float w=s.W,h=s.H;
            switch (s.Kind)
            {
                case "flowChartPredefinedProcess":
                    g.DrawLine(pen,w/8,0,w/8,h);g.DrawLine(pen,7*w/8,0,7*w/8,h);break;
                case "flowChartInternalStorage":
                    g.DrawLine(pen,w/8,0,w/8,h);g.DrawLine(pen,0,h/6,w,h/6);break;
                case "flowChartMagneticDisk": case "flowChartOnlineStorage": case "can":
                    g.DrawArc(pen,0,0,w,h/3,0,180);break;
                case "flowChartOr": g.DrawLine(pen,w/2,0,w/2,h);goto case "flowChartSort";
                case "flowChartSort": g.DrawLine(pen,0,h/2,w,h/2);break;
                case "flowChartSummingJunction":
                    g.DrawLine(pen,w*.146f,h*.146f,w*.854f,h*.854f);
                    g.DrawLine(pen,w*.146f,h*.854f,w*.854f,h*.146f);break;
            }
        }
    }
}
