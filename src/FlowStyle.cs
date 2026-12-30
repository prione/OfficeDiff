using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        static string Arrow(XElement line,string tag)
        {
            var end=Child(line,tag);
            string kind=Attr(end,"type")??"none";
            return kind=="none" ? kind : kind+"/"+(Attr(end,"w")??"med")+"/"+(Attr(end,"len")??"med");
        }

        void ReadFlowStyle(XElement node,XElement pr,FlowNode shape)
        {
            LoadTheme();
            var style=Child(node,"style");
            var fillRef=Child(style,"fillRef");
            var lineRef=Child(style,"lnRef");
            var fill=Child(pr,"solidFill");
            var gradient=Child(pr,"gradFill");
            var pattern=Child(pr,"pattFill");
            shape.FillStyle="solid";
            shape.Fill=Paint(fill,Number(fillRef,"idx")>0 ? Paint(fillRef,palette["accent1"]) : Color.Transparent);
            if (gradient!=null)
            {
                var stops=gradient.Descendants().Where(n=>n.Name.LocalName=="gs").ToArray();
                shape.FillStyle="grad"+Number(Child(gradient,"lin"),"ang")+":"+String.Join("|",
                    stops.Select(s=>Attr(s,"pos")+"="+Paint(s,Color.White).ToArgb()));
                shape.Fill=Paint(stops.FirstOrDefault(),shape.Fill);
                shape.EndFill=Paint(stops.LastOrDefault(),shape.Fill);
                shape.GradientAngle=Number(Child(gradient,"lin"),"ang")/60000f;
            }
            if (pattern!=null)
            {
                shape.Fill=Paint(Child(pattern,"fgClr"),shape.Fill);
                shape.FillStyle="pattern"+Attr(pattern,"prst")+Paint(Child(pattern,"bgClr"),Color.White).ToArgb();
            }
            if (Child(pr,"noFill")!=null) shape.Fill=Color.Transparent;
            var line=Child(pr,"ln");
            var lines=Child(formatScheme,"lnStyleLst");
            int index=(int)Number(lineRef,"idx");
            var inherited=lines!=null && index>0 ? lines.Elements().ElementAtOrDefault(index-1) : null;
            var fallback=Paint(lineRef,Color.FromArgb(51,65,85));
            shape.Stroke=Paint(Child(line,"solidFill"),Paint(Child(inherited,"solidFill"),fallback));
            if (Child(line,"noFill")!=null || (line==null && index==0 && !shape.Connector &&
                (lineRef!=null || On(Find(node,"cNvSpPr"),"txBox")))) shape.Stroke=Color.Transparent;
            if (Kind=="PowerPoint" && IsBinary && line!=null && !line.HasElements &&
                Attr(line,"w")==null && lineRef==null && !shape.Connector && shape.Kind!="line")
                shape.Stroke=Color.Transparent;
            shape.Weight=Math.Max(.1f,Math.Min(100,Number(line,"w",Number(inherited,"w",12700))/12700));
            shape.Head=Arrow(line,"headEnd");
            shape.Tail=Arrow(line,"tailEnd");
            shape.Dash=Attr(Child(line,"prstDash")??Child(inherited,"prstDash"),"val")??"solid";
            var dash=Child(line,"custDash");
            if (dash!=null) shape.Dash="custom/"+String.Join("/",dash.Elements().Select(x=>Attr(x,"d")+":"+Attr(x,"sp")));
            shape.LineStyle=(Attr(line,"cmpd")??Attr(inherited,"cmpd")??"sng")+"/"+(Attr(line,"cap")??Attr(inherited,"cap")??"flat")+
                (Child(line,"round")!=null ? "/round" : Child(line,"bevel")!=null ? "/bevel" : "/miter");
            var body=Child(node,"txBody");
            if (body==null) return;
            var font=Paint(Child(style,"fontRef"),Color.Black);
            var defaults=Find(Child(body,"lstStyle"),"defRPr");
            var props=Child(body,"bodyPr");
            string vertical=Attr(props,"anchor");
            if (vertical==null && Kind=="PowerPoint") vertical="t";
            shape.Vertical=vertical=="t" ? StringAlignment.Near : vertical=="b" ? StringAlignment.Far : StringAlignment.Center;
            shape.Runs=new List<FlowRun>();
            bool first=true;
            foreach (var p in body.Elements().Where(e=>e.Name.LocalName=="p"))
            {
                var pp=Child(p,"pPr");
                var def=Child(pp,"defRPr")??defaults;
                string align=Attr(pp,"algn");
                if (align==null && (Kind=="PowerPoint" || On(Child(Child(node,"nvSpPr"),"cNvSpPr"),"txBox"))) align="l";
                if (first) shape.Horizontal=align=="l" ? StringAlignment.Near : align=="r" ? StringAlignment.Far : StringAlignment.Center;
                else shape.Runs.Add(new FlowRun {Text="\n"});
                first=false;
                foreach (var run in p.Elements())
                {
                    string value=run.Name.LocalName=="br" ? "\n" : (string)Child(run,"t");
                    if (String.IsNullOrEmpty(value)) continue;
                    var rp=Child(run,"rPr");
                    shape.Runs.Add(new FlowRun { Text=value,
                        Size=Math.Max(4,Math.Min(144,Number(rp,"sz",Number(def,"sz",Kind=="PowerPoint" ? 1800 : 1100))/100)),
                        Bold=On(Attr(rp,"b")==null ? def : rp,"b"),
                        Ink=Paint(Child(rp,"solidFill"),Paint(Child(def,"solidFill"),font)) });
                }
            }
            shape.Text=String.Concat(shape.Runs.Select(x=>x.Text));
        }

        static void ReadFlowGeometry(XElement pr,XElement preset,FlowNode shape)
        {
            var adjustments=Children(preset,"avLst");
            shape.Adjust=new[] { .5f,.5f,.5f };
            shape.Geometry=String.Join("|",adjustments.Select(g=>Attr(g,"name")+"="+Attr(g,"fmla")));
            foreach (var g in adjustments)
            {
                string f=Attr(g,"fmla")??"",key=Attr(g,"name");
                float value;
                if (f.StartsWith("val ") && Single.TryParse(f.Substring(4),NumberStyles.Float,CultureInfo.InvariantCulture,out value)
                    && !float.IsNaN(value) && !float.IsInfinity(value))
                    shape.Adjust[key=="adj2" ? 1 : key=="adj3" ? 2 : 0]=Math.Max(-100,Math.Min(100,value/100000f));
            }
            // Some converters encode square corners as an imperceptible
            // radius. Use the visible contour for both pairing and drawing.
            if (shape.Kind=="roundRect" && adjustments.Length==1 &&
                shape.Adjust[0]>=0 && shape.Adjust[0]*Math.Min(shape.W,shape.H)<.25f)
            {
                shape.Kind="rect";
                shape.Geometry="";
            }
            var custom=Child(pr,"custGeom");
            if (custom!=null) new CustomPath(shape).Read(custom);
        }
    }
}
