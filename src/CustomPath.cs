using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // One DrawingML path can contain holes and several open figures.
        // Keep paint flags per path and use the same resolved points for display and comparison.
        internal sealed class Contour
        {
            public string Fill="norm";
            public bool Stroke=true;
            public readonly List<PointF[]> Figures=new List<PointF[]>();
        }

        sealed class PathBuilder
        {
            public readonly List<Contour> Paths=new List<Contour>();
            readonly List<PointF> line=new List<PointF>();
            public Contour Current=new Contour();
            int points;
            public PointF Last { get { return line.Count==0 ? PointF.Empty : line[line.Count-1]; } }
            public void Add(PointF p)
            {
                if (++points>200000 || !(Math.Abs(p.X)<1e8 && Math.Abs(p.Y)<1e8))
                    throw new InvalidDataException("図形の頂点数または座標が上限を超えています。");
                line.Add(p);
            }
            public void Move(PointF p) { Flush(); Add(p); }
            void Flush()
            {
                if (line.Count>1) Current.Figures.Add(line.ToArray());
                line.Clear();
            }
            public void Close() { if (line.Count>1 && Last!=line[0]) Add(line[0]); }
            public void End()
            {
                Flush();
                if (Current.Figures.Count>0) Paths.Add(Current);
                Current=new Contour();
            }
            public void Curve(PointF b,PointF c,PointF d,bool quadratic=false)
            {
                PointF a=Last;
                for (int i=1;i<=24;i++)
                {
                    float t=i/24f,u=1-t;
                    float wa=quadratic ? u*u : u*u*u,wb=quadratic ? 2*u*t : 3*u*u*t;
                    float wc=quadratic ? 0 : 3*u*t*t,wd=quadratic ? t*t : t*t*t;
                    Add(new PointF(wa*a.X+wb*b.X+wc*c.X+wd*d.X,wa*a.Y+wb*b.Y+wc*c.Y+wd*d.Y));
                }
            }
            // DrawingML angles identify rays from the ellipse center, not its
            // parametric angle. Preserve the sweep sign at the 0/360 boundary.
            public void Arc(double rx,double ry,double start,double sweep)
            {
                if (rx<=0 || ry<=0 || sweep==0) return;
                double turn=Math.PI*2;
                sweep=Math.Max(-turn,Math.Min(turn,sweep));
                Func<double,double> param=t=>Math.Atan2(rx*Math.Sin(t),ry*Math.Cos(t));
                double a=param(start),delta=param(start+sweep)-a;
                if (Math.Abs(sweep)>=turn-1e-8) delta=sweep;
                else if (delta*sweep<0) delta+=Math.Sign(sweep)*turn;
                double x=Last.X-rx*Math.Cos(a),y=Last.Y-ry*Math.Sin(a);
                int steps=Math.Max(2,(int)Math.Ceiling(Math.Abs(delta)*16));
                for (int i=1;i<=steps;i++)
                {
                    double t=a+delta*i/steps;
                    Add(new PointF((float)(x+rx*Math.Cos(t)),(float)(y+ry*Math.Sin(t))));
                }
            }
            public void Apply(FlowNode n)
            {
                End();
                if (Paths.Count==0) return;
                n.Paths=Paths;
                n.Geometry="";
                if (n.Connector && Paths.Count==1 && Paths[0].Figures.Count==1) n.Route=Paths[0].Figures[0];
                // Some paths extend beyond xfrm. Index their actual drawn extent, too.
                var b=n.Bounds;
                foreach (var contour in Paths)
                    foreach (var path in contour.Figures)
                        foreach (var p in path)
                        {
                            var v=n.World.Map(p.X,p.Y);
                            if (!(Math.Abs(v.X)<1e8 && Math.Abs(v.Y)<1e8)) throw new InvalidDataException("図形の座標が範囲外です。");
                            b=RectangleF.FromLTRB(Math.Min(b.Left,v.X),Math.Min(b.Top,v.Y),
                                Math.Max(b.Right,v.X),Math.Max(b.Bottom,v.Y));
                        }
                n.Bounds=b;
            }
        }

        sealed class CustomPath
        {
            const double Rad=Math.PI/10800000;
            readonly FlowNode node;
            readonly PathBuilder path=new PathBuilder();
            readonly Dictionary<string,double> vars=new Dictionary<string,double>();
            bool unresolved;
            public CustomPath(FlowNode n)
            {
                node=n;
                double w=n.W*12700d,h=n.H*12700d;
                vars["w"]=vars["r"]=w; vars["h"]=vars["b"]=h;vars["l"]=vars["t"]=0;
                vars["hc"]=w/2;vars["vc"]=h/2;vars["ss"]=Math.Min(w,h);vars["ls"]=Math.Max(w,h);
                foreach (int i in new[]{2,3,4,5,6,8,10,12,16,20,24,32})
                {
                    vars["wd"+i]=w/i; vars["hd"+i]=h/i;vars["ssd"+i]=vars["ss"]/i;
                    vars["cd"+i]=21600000d/i;
                    for (int j=3;j<i;j+=2) vars[j+"cd"+i]=21600000d*j/i;
                }
            }

            double Val(string s)
            {
                double v;
                if (s==null) return 0;
                if (vars.TryGetValue(s,out v)) return v;
                if (Double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out v) && Math.Abs(v)<1e20) return v;
                unresolved=true;return 0;
            }
            double Evaluate(string f)
            {
                var a=f.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if (a.Length<2) { unresolved=true;return 0; }
                double x=Val(a[1]),y=a.Length>2 ? Val(a[2]) : 0,z=a.Length>3 ? Val(a[3]) : 0;
                switch (a[0])
                {
                    case "val":return x;
                    case "*/":return z==0 ? 0 : x*y/z;
                    case "+-":return x+y-z;
                    case "+/":return z==0 ? 0 : (x+y)/z;
                    case "?:":return x>0 ? y : z;
                    case "abs":return Math.Abs(x);
                    case "at2":return Math.Atan2(y,x)/Rad;
                    case "cat2":return x*Math.Cos(Math.Atan2(z,y));
                    case "sat2":return x*Math.Sin(Math.Atan2(z,y));
                    case "cos":return x*Math.Cos(y*Rad);
                    case "sin":return x*Math.Sin(y*Rad);
                    case "tan":return x*Math.Tan(y*Rad);
                    case "max":return Math.Max(x,y);
                    case "min":return Math.Min(x,y);
                    case "mod":return Math.Sqrt(x*x+y*y+z*z);
                    case "sqrt":return Math.Sqrt(Math.Max(0,x));
                    case "pin":return Math.Max(x,Math.Min(y,z));
                    default:unresolved=true;return 0;
                }
            }
            PointF Point(XElement pt,double sx,double sy)
            { return new PointF((float)(Val(Attr(pt,"x"))*sx),(float)(Val(Attr(pt,"y"))*sy)); }

            public void Read(XElement geom)
            {
                foreach (var g in Children(geom,"avLst").Concat(Children(geom,"gdLst")))
                {
                    string name=Attr(g,"name");
                    if (name==null) continue;
                    double v=Evaluate(Attr(g,"fmla")??"");
                    if (vars.Count>16384 || !(Math.Abs(v)<1e20)) throw new InvalidDataException("図形の計算式が上限を超えています。");
                    vars[name]=v;
                }
                const double unit=1d/12700;
                var sites=Children(geom,"cxnLst");
                if (sites.Length>0) node.Sites=sites.Select(c=>Point(Child(c,"pos"),unit,unit)).ToArray();
                var rect=Child(geom,"rect");
                if (rect!=null)
                {
                    Func<string,float> edge=k=>(float)(Val(Attr(rect,k))*unit);
                    var box=RectangleF.FromLTRB(edge("l"),edge("t"),edge("r"),edge("b"));
                    if (box.Width>0 && box.Height>0 && box.Width<1e7 && box.Height<1e7) node.TextBox=box;
                }
                foreach (var part in Children(geom,"pathLst"))
                {
                    double w=Number(part,"w"),h=Number(part,"h");
                    double sx=w>0 ? node.W/w : unit,sy=h>0 ? node.H/h : unit;
                    path.Current.Fill=Attr(part,"fill")??"norm";
                    path.Current.Stroke=Attr(part,"stroke")==null || On(part,"stroke");
                    foreach (var c in part.Elements())
                    {
                        var pts=c.Elements().Take(3).Select(p=>Point(p,sx,sy)).ToArray();
                        switch (c.Name.LocalName)
                        {
                            case "moveTo":if (pts.Length>0) path.Move(pts[0]);break;
                            case "lnTo":if (pts.Length>0) path.Add(pts[0]);break;
                            case "cubicBezTo":if (pts.Length==3) path.Curve(pts[0],pts[1],pts[2]);break;
                            case "quadBezTo":if (pts.Length==2) path.Curve(pts[0],pts[1],pts[1],true);break;
                            case "arcTo":path.Arc(Val(Attr(c,"wR"))*sx,Val(Attr(c,"hR"))*sy,
                                Val(Attr(c,"stAng"))*Rad,Val(Attr(c,"swAng"))*Rad);break;
                            case "close":path.Close();break;
                            default:unresolved=true;break;
                        }
                    }
                    path.End();
                }
                path.Apply(node);
                if (unresolved || node.Paths==null) node.Geometry=geom.ToString(SaveOptions.DisableFormatting);
            }
        }

        static bool SameContours(FlowNode a,FlowNode b)
        {
            if (a.Geometry!=b.Geometry) return false;
            if (a.Paths==null || b.Paths==null) return a.Paths==b.Paths;
            if (a.Paths.Count!=b.Paths.Count) return false;
            // Compare evaluated local coordinates, independent of arbitrary
            // path units, guide names and rounding introduced by Office.
            const double tol=1.8;
            for (int i=0;i<a.Paths.Count;i++)
            {
                var x=a.Paths[i];var y=b.Paths[i];
                if (x.Fill!=y.Fill || x.Stroke!=y.Stroke || x.Figures.Count!=y.Figures.Count) return false;
                for (int j=0;j<x.Figures.Count;j++)
                {
                    var left=x.Figures[j];var right=y.Figures[j];
                    if (left.Length!=right.Length) return false;
                    for (int k=0;k<left.Length;k++)
                    {
                        double dx=left[k].X-right[k].X,dy=left[k].Y-right[k].Y;
                        var m=a.World;
                        if (Math.Abs(m.A*dx+m.C*dy)>tol || Math.Abs(m.B*dx+m.D*dy)>tol) return false;
                    }
                }
            }
            return true;
        }
    }
}
