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
        // A Word text box contains a separate story. Reuse the vector renderer
        // and run comparer, without adding its paragraphs to the main story.
        static XElement WordCaption(XElement shape,string anchor)
        {
            var content=Find(shape,"txbxContent");
            if (content==null) return null;
            var body=new XElement("txBody",new XElement("bodyPr",new XAttribute("anchor",anchor)));
            foreach (var p in content.Descendants().Where(e=>e.Name.LocalName=="p" &&
                e.Ancestors().First(a=>a.Name.LocalName=="txbxContent")==content))
            {
                var pp=Child(p,"pPr");
                string alignment=Attr(Child(pp,"jc"),"val");
                string align=alignment=="right" ? "r" : alignment=="center" ? "ctr" : "l";
                var para=new XElement("p",new XElement("pPr",new XAttribute("algn",align)));
                foreach (var r in p.Descendants().Where(e=>e.Name.LocalName=="r" &&
                    !e.Ancestors().Any(a=>a.Name.LocalName=="del")))
                {
                    var prop=Child(r,"rPr");
                    var defaults=Child(pp,"rPr");
                    var color=Child(prop,"color")??Child(defaults,"color");
                    string value=Attr(color,"val");
                    var format=new XElement("rPr",
                        new XAttribute("sz",Number(Child(prop,"sz")??Child(defaults,"sz"),"val",22)*50),
                        new XAttribute("b",Bold(Child(prop,"b")==null ? defaults : prop) ? "1" : "0"));
                    if (value!=null && value!="auto") format.Add(SolidWordColor(value));
                    foreach (var t in r.Elements())
                    {
                        string name=t.Name.LocalName;
                        if (name=="br" || name=="cr") para.Add(new XElement("br"));
                        if (name=="t" || name=="tab")
                            para.Add(new XElement("r",format,new XElement("t",name=="tab" ? "\t" : t.Value)));
                    }
                }
                body.Add(para);
            }
            // Binary export appends an empty paragraph at the story boundary.
            var last=body.LastNode as XElement;
            if (last!=null && last.Name=="p" && last.Value.Length==0) last.Remove();
            return body;
        }

        static XElement SolidWordColor(string value)
        {
            return new XElement("solidFill",new XElement("srgbClr",new XAttribute("val",value.TrimStart('#').Split(' ')[0])));
        }

        static XElement WordVector(XElement doc,XElement pr,XElement style,XElement caption,RectangleF box)
        {
            var old=Child(pr,"xfrm");
            var xf=new XElement("xfrm",old==null ? null : old.Attributes(),
                new XElement("off",new XAttribute("x",box.X*12700),new XAttribute("y",box.Y*12700)),
                new XElement("ext",new XAttribute("cx",box.Width*12700),new XAttribute("cy",box.Height*12700)));
            if (old==null) pr.AddFirst(xf); else old.ReplaceWith(xf);
            var info=new XElement("cNvPr",new XAttribute("id",Attr(doc,"id")??""),
                new XAttribute("name",Attr(doc,"name")??""));
            return new XElement("sp",new XElement("nvSpPr",info),pr,style,caption);
        }

        static float VmlLength(string s)
        {
            s=(s??"").Trim();
            float n;
            float factor=s.EndsWith("in") ? 72 : s.EndsWith("px") ? .75f :
                s.EndsWith("cm") ? 72/2.54f : s.EndsWith("mm") ? 72/25.4f : 1;
            return Single.TryParse(s.TrimEnd('p','t','i','n','x','c','m'),NumberStyles.Float,
                CultureInfo.InvariantCulture,out n) && Math.Abs(n)<1e7 ? n*factor : 0;
        }

        static PointF VmlPoint(string value)
        {
            string[] pair=(value??"").Split(',');
            return pair.Length==2 ? new PointF(VmlLength(pair[0]),VmlLength(pair[1])) : PointF.Empty;
        }

        static bool Off(string value) { return value=="f" || value=="false" || value=="0" || value=="off"; }

        static XElement WordVml(XElement part,float left,float top,float y)
        {
            var shape=part.Elements().FirstOrDefault(e=>e.Name.LocalName=="rect" || e.Name.LocalName=="oval" ||
                e.Name.LocalName=="roundrect" || e.Name.LocalName=="line" || e.Name.LocalName=="shape");
            if (shape==null || Find(shape,"imagedata")!=null || Find(shape,"imageData")!=null) return null;
            string kind=shape.Name.LocalName;
            if (kind=="oval") kind="ellipse";
            if (kind=="roundrect") kind="roundRect";
            if (kind=="shape") kind="rect";
            var attrs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in (Attr(shape,"style")??"").Split(';'))
            {
                int i=field.IndexOf(':');
                if (i>0) attrs[field.Substring(0,i).Trim()]=field.Substring(i+1).Trim();
            }
            Func<string,string> get=k=>attrs.ContainsKey(k) ? attrs[k] : "";
            string relative=get("mso-position-vertical-relative");
            var box=new RectangleF(get("mso-position-horizontal-relative")=="page" ? 0 : left,
                relative=="page" ? 0 : relative=="margin" ? top : y,
                VmlLength(get("width")),VmlLength(get("height")));
            box.Offset(VmlLength(get("margin-left"))+VmlLength(get("left")),
                VmlLength(get("margin-top"))+VmlLength(get("top")));
            if (kind=="line")
            {
                var a=VmlPoint(Attr(shape,"from"));
                var b=VmlPoint(Attr(shape,"to"));
                box.Offset(a); box.Width=b.X-a.X;box.Height=b.Y-a.Y;
            }
            if (box.Width==0 && box.Height==0) return null;
            var stroke=Child(shape,"stroke");
            var fill=Child(shape,"fill");
            string weight=Attr(shape,"strokeweight")??Attr(stroke,"weight")??"1pt";
            float thickness=VmlLength(weight);
            // The embedded DOC converter emits unqualified EMU stroke weights.
            if (thickness<1000 || weight.EndsWith("pt")) thickness*=12700;
            var ln=new XElement("ln",new XAttribute("w",thickness),
                Off(Attr(shape,"stroked")) || Off(Attr(stroke,"on")) ? new XElement("noFill") :
                SolidWordColor(Attr(shape,"strokecolor")??Attr(stroke,"color")??"000000"));
            var prop=new XElement("spPr",new XElement("xfrm",new XAttribute("rot",VmlLength(get("rotation"))*60000)),
                new XElement("prstGeom",new XAttribute("prst",kind)),
                kind=="line" || Off(Attr(shape,"filled")) || Off(Attr(fill,"on")) ? new XElement("noFill") :
                    SolidWordColor(Attr(shape,"fillcolor")??Attr(fill,"color")??"FFFFFF"),ln);
            string v=get("v-text-anchor");
            return WordVector(shape,prop,null,WordCaption(shape,v.StartsWith("middle") ? "ctr" : v.StartsWith("bottom") ? "b" : "t"),box);
        }

        static float WordOffset(XElement position,float margin,float current)
        {
            string relative=Attr(position,"relativeFrom");
            float origin=relative=="page" ? 0 : relative=="paragraph" || relative=="line" || relative=="character" ? current : margin;
            return origin+EmuValue(Child(position,"posOffset"));
        }

        static void SelectWordDrawing(XElement root)
        {
            // Select exactly one branch. The fallback often repeats the
            // entire caption, and must never become another body paragraph.
            foreach (var alt in root.Descendants().Where(e=>e.Name.LocalName=="AlternateContent").Reverse().ToList())
            {
                var choice=Child(alt,"Choice");
                var fallback=Child(alt,"Fallback");
                if (fallback!=null && Find(choice,"wsp")==null && Find(choice,"relIds")==null &&
                    Find(choice,"pic")==null && Find(choice,"custGeom")==null) choice=fallback;
                if (choice!=null) alt.ReplaceWith(choice.Elements().ToArray());
            }
        }
    }
}
