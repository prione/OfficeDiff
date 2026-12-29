using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        static string Relationship(XElement element)
        {
            var id = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" &&
                a.Name.NamespaceName.EndsWith("/relationships",StringComparison.Ordinal));
            return id == null ? null : id.Value;
        }

        void SlidePages()
        {
            const string main = "ppt/presentation.xml";
            var presentation = Part(main);
            var size = Find(presentation,"sldSz");
            float width = Number(size,"cx",9144000)/12700, height = Number(size,"cy",6858000)/12700;
            foreach (var id in presentation.Descendants().Where(e => e.Name.LocalName == "sldId"))
            {
                string path = Resolve(main,Relationship(id));
                PageIdentity((string)id.Attribute("id"),path);
                views.Add(frame => {
                    var slide = Part(path);
                    using (var canvas = new QuickCanvas(frame,width,height))
                    {
                        var art=PageArt(frame,width,height);
                        var paint=new List<Action>();
                        var bg = Find(slide,"bg");
                        if (bg != null) canvas.Box(new RectangleF(0,0,width,height),DrawingInk(bg,Color.White),false);
                        foreach (var alternative in slide.Descendants().Where(e=>e.Name.LocalName=="AlternateContent").ToArray())
                            if (Find(Child(alternative,"Choice"),"relIds")!=null)
                                alternative.Elements().Where(e=>e.Name.LocalName=="Fallback").Remove();
                        var groups=new HashSet<XElement>();
                        foreach (var shape in slide.Descendants().Where(e=>ArtElement(e) || e.Name.LocalName=="graphicFrame"))
                        {
                            stop.ThrowIfCancellationRequested();
                            if (shape.Ancestors().Any(groups.Contains)) continue;
                            bool group=shape.Name.LocalName=="grpSp";
                            // An empty placeholder can be present only in the old file.
                            if (!group && shape.Name.LocalName=="sp" && Find(shape,"ph")!=null &&
                                Find(shape,"t")==null && Find(Child(shape,"spPr"),"solidFill")==null && Find(shape,"blip")==null)
                                continue;
                            bool diagram=Find(shape,"relIds")!=null;
                            if (diagram || group || shape.Name.LocalName=="cxnSp" || Find(shape,"custGeom")!=null ||
                                (shape.Name.LocalName=="sp" && Find(shape,"ph")==null && Find(shape,"xfrm")!=null && Find(shape,"prstGeom")!=null))
                            {
                                if (group) groups.Add(shape);
                                int start=art.Drawings.Count;
                                ReadArt(art.Index.Flow,path,shape,null,Transform2D.ScaleAt(0,0),art.Drawings,0);
                                for (int i=start;i<art.Drawings.Count;i++)
                                {
                                    var item=art.Drawings[i];
                                    paint.Add(()=>PaintDrawing(canvas,item));
                                }
                                continue;
                            }
                            var xf = Find(shape,"xfrm");
                            var off = Find(xf,"off");
                            var ext = Find(xf,"ext");
                            string ph = Attr(Find(shape,"ph"),"type");
                            bool title = ph == "title" || ph == "ctrTitle";
                            var area = xf == null ? new RectangleF(width*.05f,title ? 20 : 100,width*.9f,title ? 65 : height-120)
                                : new RectangleF(Number(off,"x")/12700,Number(off,"y")/12700,
                                    Number(ext,"cx")/12700,Number(ext,"cy")/12700);
                            var table=shape.Name.LocalName=="graphicFrame" ? Find(shape,"tbl") : null;
                            if (table!=null) paint.Add(()=>SlideTable(canvas,art,table,area));
                            else if (shape.Name.LocalName == "pic") paint.Add(()=>QuickImage(canvas,path,shape,area));
                            else paint.Add(()=>DrawShape(canvas,shape,area,title));
                        }
                        // Resolve connectors after later targets are known, preserving z order.
                        foreach (var draw in paint) { stop.ThrowIfCancellationRequested(); draw(); }
                    }
                });
            }
        }

        static Color DrawingInk(XElement node,Color fallback)
        {
            return Ink(Attr(Find(node,"srgbClr"),"val"),fallback);
        }

        static void DrawShape(QuickCanvas canvas,XElement shape,RectangleF area,bool title)
        {
            var prop = Find(shape,"spPr");
            var fill=Child(prop,"solidFill");
            if (fill!=null) canvas.Box(area,DrawingInk(fill,Color.Transparent),false);
            float y = area.Y+3;
            foreach (var p in shape.Descendants().Where(e => e.Name.LocalName == "p"))
            {
                float x = area.X+5, line = 0;
                foreach (var run in p.Elements().Where(e => e.Name.LocalName == "r" || e.Name.LocalName == "fld"))
                {
                    var rp = Find(run,"rPr");
                    var text = Find(run,"t");
                    if (text == null) continue;
                    float size = Number(rp,"sz",title ? 3000 : 1800)/100;
                    x += canvas.Run(text.Value,x,y,area.Right,size,title || Attr(rp,"b") == "1",DrawingInk(rp,Color.Black));
                    line = Math.Max(line,size*1.45f);
                }
                y += Math.Max(line,14);
            }
        }
    }
}
