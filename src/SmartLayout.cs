using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        enum Arrangement { Tree,Linear,Process,Cycle,Pyramid,Grid,Venn }
        internal sealed class SmartDiagram
        {
            public string Style;
            public FlowNode Frame;
            public readonly List<FlowNode> Members=new List<FlowNode>();
        }

        // Recognize supported DrawingML algorithms before consulting preset IDs.
        // Unrecognized composite definitions retain their hierarchy as a fallback.
        sealed class SmartPlan
        {
            public Arrangement Mode;
            public bool Vertical,Reverse,Snake;
            public float Gap=.10f,Start=-90,Span=360,Aspect;
            public string Preset,Signature;
            public XElement Colors;
            public int Columns;

            public static SmartPlan Read(XElement layout,string layoutId,XElement colors)
            {
                var plan=new SmartPlan { Colors=colors };
                var tree=Child(layout,"layoutNode");
                var algs=tree==null ? new XElement[0] :
                    tree.Descendants().Where(x=>x.Name.LocalName=="alg").ToArray();
                var alg=algs.FirstOrDefault(x=>new[]{"lin","cycle","hierRoot","hierChild","pyra","snake"}.Contains(Attr(x,"type")));
                string kind=Attr(alg,"type");
                var args=alg==null ? new XElement[0] : alg.Elements().Where(x=>x.Name.LocalName=="param").ToArray();
                Func<string,string> arg=key=>Attr(args.FirstOrDefault(x=>Attr(x,"type")==key),"val");
                Func<string,float,float> number=(key,fallback)=>Number(args.FirstOrDefault(x=>Attr(x,"type")==key),"val",fallback);
                string id=((Attr(layout,"uniqueId")??"")+" "+layoutId).ToLowerInvariant();
                string direction=arg("linDir")??arg("hierDir")??"";
                bool process=id.Contains("process") || id.Contains("arrow") || id.Contains("chevron") || id.Contains("step");
                switch (kind)
                {
                    case "hierRoot": case "hierChild": plan.Mode=Arrangement.Tree;break;
                    case "lin": plan.Mode=process ? Arrangement.Process : Arrangement.Linear;break;
                    case "cycle": plan.Mode=id.Contains("venn") ? Arrangement.Venn : Arrangement.Cycle;break;
                    case "pyra": plan.Mode=Arrangement.Pyramid;break;
                    case "snake": plan.Mode=Arrangement.Grid;break;
                    default:
                        if (id.Contains("venn")) plan.Mode=Arrangement.Venn;
                        else if (id.Contains("cycle") || id.Contains("circular") || id.Contains("radial")) plan.Mode=Arrangement.Cycle;
                        else if (id.Contains("pyra")) plan.Mode=Arrangement.Pyramid;
                        else if (id.Contains("matrix") || id.Contains("grid") || id.Contains("default")) plan.Mode=Arrangement.Grid;
                        else if (process) plan.Mode=Arrangement.Process;
                        else if (id.Contains("list") || id.Contains("lin1")) plan.Mode=Arrangement.Linear;
                        else plan.Mode=Arrangement.Tree;
                        break;
                }
                plan.Vertical=direction!="" ? direction=="fromT" || direction=="fromB" :
                    arg("flowDir")=="col" || id.Contains("vert") || id.Contains("vlist");
                plan.Reverse=direction=="fromR" || direction=="fromB" || id.Contains("inverted") || arg("grDir")=="tR";
                plan.Snake=arg("contDir")=="revDir";
                plan.Start=number("stAng",-90);
                plan.Span=Math.Max(-360,Math.Min(360,number("spanAng",360)));
                plan.Aspect=number("ar",0);
                if (tree!=null)
                {
                    var shapes=tree.Descendants().Where(x=>x.Name.LocalName=="shape").Select(x=>Attr(x,"type"));
                    plan.Preset=shapes.FirstOrDefault(x=>x!=null && x!="none" && x!="conn" && x!="line");
                    foreach (var c in tree.Descendants().Where(x=>x.Name.LocalName=="constr"))
                    {
                        string type=Attr(c,"type"),target=(Attr(c,"forName")??"").ToLowerInvariant();
                        float factor=Number(c,"fact",-1);
                        if ((type=="sp" || target.Contains("sibtrans") || target=="space") && factor>=0 && factor<=.8f)
                            plan.Gap=factor;
                        if (type=="h" && Attr(c,"refType")=="w" && target.Contains("node") && factor>.01 && factor<=10)
                            plan.Aspect=1/factor;
                        if (type=="w" && Attr(c,"refType")=="w" && target.Contains("node") && factor>.01 && factor<1)
                            plan.Columns=Math.Max(1,(int)Math.Round(1/factor));
                    }
                }
                plan.Signature=String.Join("/",new object[]{plan.Mode,plan.Vertical,plan.Reverse,plan.Snake,plan.Gap,
                    plan.Start,plan.Span,plan.Aspect,plan.Columns,plan.Preset});
                return plan;
            }
        }

        static RectangleF InsetSlot(float x,float y,float w,float h,float gap)
        {
            return new RectangleF(x+w*gap/2,y+h*gap/2,w*(1-gap),h*(1-gap));
        }

        // Allocate a span per subtree, then center the manager over its own
        // descendants. Use level order to keep deep or cyclic inputs bounded.
        static void SmartTree(List<SmartPoint> ordered,Dictionary<string,SmartPoint> nodes,float w,float h,float gap)
        {
            foreach (var pt in ordered)
            {
                var ancestor=pt;
                for (int i=0;i<64 && ancestor.Parent!=null;i++)
                {
                    ancestor=nodes[ancestor.Parent];
                    if (ancestor==pt) break;
                    pt.Level++;
                }
            }
            var levels=ordered.GroupBy(p=>p.Level).OrderByDescending(g=>g.Key).ToArray();
            var subset=new HashSet<SmartPoint>(ordered);
            foreach (var group in levels)
                foreach (var p in group)
                {
                    p.Span=Math.Max(p.Span,1);
                    if (p.Parent==null) continue;
                    var parent=nodes[p.Parent];
                    if (subset.Contains(parent) && parent.Level<p.Level)
                    {
                        parent.Span+=p.Span;
                        p.Above=parent;
                    }
                }
            float step=w/ordered.Where(x=>x.Above==null).Sum(x=>x.Span);
            float row=h/levels.Length,top=0,rootX=0;
            foreach (var group in levels.Reverse())
            {
                foreach (var p in group)
                {
                    float x=p.Above==null ? rootX : p.Above.ChildX;
                    p.ChildX=x;
                    float width=p.Span*step;
                    if (p.Above==null) rootX+=width;else p.Above.ChildX+=width;
                    float slot=Math.Min(width,Math.Max(w*.24f,step));
                    p.Box=InsetSlot(x+(width-slot)/2,top,slot,row,Math.Max(.18f,gap));
                }
                top+=row;
            }
        }

        static void SmartSlots(SmartPlan plan,RectangleF frame,List<SmartPoint> points,Dictionary<string,SmartPoint> nodes)
        {
            float w=frame.Width,h=frame.Height,gap=plan.Gap;
            int count=points.Count;
            if (plan.Mode==Arrangement.Tree)
            {
                SmartTree(points,nodes,w,h,gap);
                return;
            }
            bool linear=plan.Mode==Arrangement.Linear || plan.Mode==Arrangement.Process;
            int cols=linear ? (plan.Vertical ? 1 : count) : plan.Columns>0 ? plan.Columns :
                (int)Math.Ceiling(Math.Sqrt(count*(plan.Aspect>.01f ? w/h/plan.Aspect : 1)));
            cols=Math.Max(1,Math.Min(count,cols));
            if (plan.Vertical && !linear) cols=(count+cols-1)/cols;
            int rows=(count+cols-1)/cols;
            for (int i=0;i<count;i++)
            {
                int j=plan.Reverse ? count-1-i : i;
                var p=points[i];
                if (plan.Mode==Arrangement.Cycle || plan.Mode==Arrangement.Venn)
                {
                    bool venn=plan.Mode==Arrangement.Venn;
                    float unit=Math.Min(w,h);
                    float size=count==1 ? unit*.85f : venn ? unit*.61f :
                        unit*Math.Min(.425f,(float)(2.1/count));
                    double angle=(plan.Start+plan.Span*j/(Math.Abs(plan.Span)==360 ? count : Math.Max(1,count-1)))*Math.PI/180;
                    double radius=count==1 ? 0 : venn ? unit*.18 : (unit-size)*.47;
                    p.Box=new RectangleF((w-size)/2+(float)(Math.Cos(angle)*radius),
                        (h-size)/2+(float)(Math.Sin(angle)*radius),size,size);
                }
                else if (plan.Mode==Arrangement.Pyramid)
                {
                    float width=w*(j+1)/count;
                    p.Box=InsetSlot((w-width)/2,h*j/count,width,h/count,Math.Min(gap,.05f));
                    p.Taper=.5f/(j+1);
                }
                else
                {
                    int col=plan.Vertical ? j/rows : j%cols;
                    int row=plan.Vertical ? j%rows : j/cols;
                    if (plan.Snake && row%2!=0) col=cols-1-col;
                    p.Box=InsetSlot(col*w/cols,row*h/rows,w/cols,h/rows,gap);
                }
            }
        }

        void SmartLayout(FlowSheet sheet,string scope,RectangleF rect,Transform2D world,List<SmartPoint> missing,
            Dictionary<string,SmartPoint> nodes,List<SheetDrawing> drawings,bool full,SmartPlan plan)
        {
            var points=missing.OrderBy(p=>p.Parent!=null).ThenBy(p=>p.Order).ToList();
            SmartSlots(plan,rect,points,nodes);
            int first=drawings.Count;
            var colors=plan.Colors==null ? null :
                plan.Colors.Descendants().FirstOrDefault(x=>x.Name.LocalName=="fillClrLst" && x.HasElements);
            var paletteItems=colors==null ? new XElement[0] : colors.Elements().ToArray();
            int i=0;
            foreach (var pt in points)
            {
                stop.ThrowIfCancellationRequested();
                var box=pt.Box;
                var settings=Child(pt.Source,"prSet");
                var xf=Child(Child(pt.Source,"spPr"),"xfrm");
                var off=Child(xf,"off"); var ext=Child(xf,"ext");
                if (off!=null && Emu(ext,"cx")>0 && Emu(ext,"cy")>0)
                    box=new RectangleF(Emu(off,"x"),Emu(off,"y"),Emu(ext,"cx"),Emu(ext,"cy"));
                box.X+=rect.Width*Number(settings,"custLinFactX")/100000;
                box.Y+=rect.Height*Number(settings,"custLinFactY")/100000;
                box.Width*=Math.Max(.01f,Number(settings,"custScaleX",100000)/100000);
                box.Height*=Math.Max(.01f,Number(settings,"custScaleY",100000)/100000);
                var angle=Number(settings,"custAng",Number(xf,"rot"))/60000;
                var node=pt.Visual=new FlowNode { Id=scope+pt.Id,Sheet=sheet,Order=sheet.Nodes.Count,
                    W=box.Width,H=box.Height,World=world.Place(box,angle,false,false),Angle=angle,Geometry="",Generated=true };
                var element=new XElement("sp",new XElement("spPr"));
                SmartContent(element,pt.Source);
                var props=Child(element,"spPr");
                var preset=Child(props,"prstGeom");
                string kind=plan.Preset??"roundRect";
                if (plan.Mode==Arrangement.Process && plan.Preset==null) kind=plan.Vertical ? "downArrow" : "chevron";
                if (plan.Mode==Arrangement.Cycle || plan.Mode==Arrangement.Venn) kind=plan.Preset??"ellipse";
                if (plan.Mode==Arrangement.Pyramid) { kind="pyramidBand";node.Taper=pt.Taper; }
                node.Kind=Attr(preset,"prst")??(Child(props,"custGeom")==null ? kind : "custom");
                Register(node);
                ReadFlowStyle(element,props,node);
                if (node.Fill.A==0 && Child(props,"noFill")==null && Child(props,"solidFill")==null)
                {
                    node.AutoFill=true;
                    var color=Color.FromArgb(220,235,254);
                    if (paletteItems.Length!=0) color=Paint(new XElement("fill",paletteItems[i%paletteItems.Length]),color);
                    if (plan.Mode==Arrangement.Venn)
                    {
                        if (paletteItems.Length==0) color=palette["accent"+(1+i%6)];
                        color=Color.FromArgb(120,color);
                    }
                    node.Fill=color;
                }
                ReadFlowGeometry(props,preset,node);
                // Keep the caption clear of the intersecting outlines. This
                // offset belongs to the viewer, not the editable text box.
                if (plan.Mode==Arrangement.Venn && node.Kind=="ellipse" && points.Count>1 &&
                    node.TextBox.IsEmpty && off==null)
                {
                    double direction=Math.Atan2(pt.Box.Top+(pt.Box.Height-rect.Height)/2,
                        pt.Box.Left+(pt.Box.Width-rect.Width)/2);
                    float dx=(float)Math.Cos(direction),dy=(float)Math.Sin(direction);
                    float tw=.65f-.20f*Math.Abs(dx);
                    node.DisplayLabel=new RectangleF((.5f+.23f*dx-tw/2)*node.W,
                        (.36f+.23f*dy)*node.H,tw*node.W,.28f*node.H);
                }
                drawings.Add(new SheetDrawing {Shape=node,Bounds=node.Bounds});
                i++;
            }
            if (!full) return;
            var lines=new List<SheetDrawing>();
            for (int n=0;n<points.Count;n++)
            {
                var pt=points[n];
                bool cycle=plan.Mode==Arrangement.Cycle && points.Count>1;
                var from=cycle ? points[(n+points.Count-1)%points.Count] :
                    plan.Mode==Arrangement.Tree && pt.Parent!=null ? nodes[pt.Parent] : null;
                if (from==null || from.Visual==null || from==pt) continue;
                var a=from.Visual; var b=pt.Visual;
                string start="2",end="0";
                if (cycle)
                {
                    double angle=Math.Atan2(b.Bounds.Y-a.Bounds.Y,b.Bounds.X-a.Bounds.X);
                    int site=((int)Math.Round(-angle*4/Math.PI)+6)&7;
                    start=site.ToString();end=((site+4)&7).ToString();
                }
                var wire=new FlowNode { Sheet=sheet,Kind=cycle ? "straightConnector1" : "bentConnector3",
                    Connector=true,GuideLine=true,World=world,Start=a.Id,StartSite=start,End=b.Id,EndSite=end,
                    Adjust=new[]{.5f,.5f,.5f},Stroke=Color.SlateGray,Weight=1.4f,Head="none",
                    Tail=cycle ? "triangle/med/med" : "none",Dash="solid",LineStyle="sng/flat/miter" };
                lines.Add(new SheetDrawing {Shape=wire});
            }
            drawings.InsertRange(first,lines);
        }
    }
}
