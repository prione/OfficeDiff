using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        sealed class SmartPoint
        {
            public string Id,Parent;
            public int Order,Level;
            public RectangleF Box;
            public float Taper,ChildX,Span;
            public SmartPoint Above;
            public readonly List<SmartPoint> Links=new List<SmartPoint>();
            public XElement Source;
            public FlowNode Visual;
        }

        string Related(string part,string key)
        {
            string path;
            return key!=null && Links(part).TryGetValue(key,out path) && zip.GetEntry(path)!=null ? path : null;
        }

        static string SmartText(XElement body)
        {
            return body==null ? "" : String.Concat(body.Descendants().Where(x=>x.Name.LocalName=="t").Select(t=>t.Value));
        }

        // Text belongs to the editable data model. The saved drawing has the
        // effective style and placement, and may still contain an older value.
        static void SmartContent(XElement shape,XElement point)
        {
            var model=Child(point,"t");
            var cached=Child(shape,"txBody");
            if (model!=null && Child(model,"p")!=null)
            {
                var body=new XElement("txBody");
                body.Add(Child(cached,"bodyPr")??Child(model,"bodyPr"),Child(cached,"lstStyle")??Child(model,"lstStyle"));
                var original=cached==null ? new XElement[0] : cached.Elements().Where(e=>e.Name.LocalName=="p").ToArray();
                int i=0;
                foreach (var para in model.Elements().Where(e=>e.Name.LocalName=="p"))
                {
                    var copy=new XElement(para);
                    var basis=original.ElementAtOrDefault(i++);
                    var defaults=Child(basis,"pPr");
                    var pp=Child(copy,"pPr");
                    if (pp==null && defaults!=null) copy.AddFirst(defaults);
                    else if (pp!=null && defaults!=null)
                    {
                        if (Attr(pp,"algn")==null) pp.SetAttributeValue("algn",Attr(defaults,"algn"));
                        if (Child(pp,"defRPr")==null) pp.Add(Child(defaults,"defRPr"));
                    }
                    var runs=basis==null ? new XElement[0] : basis.Elements().Where(e=>e.Name.LocalName=="r").ToArray();
                    int j=0;
                    foreach (var run in copy.Elements().Where(e=>e.Name.LocalName=="r"))
                    {
                        var template=Child(runs.ElementAtOrDefault(j++)??runs.FirstOrDefault(),"rPr");
                        if (template==null) continue;
                        var rp=Child(run,"rPr");
                        if (rp==null) run.AddFirst(template);
                        else
                        {
                            foreach (string prop in new[]{"sz","b"})
                                if (Attr(rp,prop)==null) rp.SetAttributeValue(prop,Attr(template,prop));
                            if (Child(rp,"solidFill")==null) rp.Add(Child(template,"solidFill"));
                        }
                    }
                    body.Add(copy);
                }
                if (cached==null) shape.Add(body); else cached.ReplaceWith(body);
            }
            var props=Child(point,"spPr");
            var surface=Child(shape,"spPr");
            if (props==null || surface==null) return;
            foreach (var part in props.Elements())
            {
                string tag=part.Name.LocalName;
                if (tag.EndsWith("Fill",StringComparison.Ordinal))
                    surface.Elements().Where(e=>e.Name.LocalName.EndsWith("Fill",StringComparison.Ordinal)).Remove();
                else if (tag=="ln") surface.Elements().Where(e=>e.Name.LocalName=="ln").Remove();
                else if (tag=="prstGeom" || tag=="custGeom")
                    surface.Elements().Where(e=>e.Name.LocalName=="prstGeom" || e.Name.LocalName=="custGeom").Remove();
                else continue;
                surface.Add(part);
            }
        }

        void ReadSmartArt(FlowSheet sheet,string part,XElement frame,XElement anchor,Transform2D parent,
            List<SheetDrawing> drawings,int depth)
        {
            var ids=Find(frame,"relIds");
            string dataPath=Related(part,Attr(ids,"dm"));
            if (dataPath==null) return;
            var data=Part(dataPath);
            var transform=Child(frame,"xfrm");
            var rect=AnchorBox(anchor,transform);
            if (rect.Width<=0 || rect.Height<=0) return;
            var world=parent.Place(rect,Number(transform,"rot")/60000,On(transform,"flipH"),On(transform,"flipV"));
            string scope="smart"+(++sheet.DiagramCount)+"/";
            var nodes=new Dictionary<string,SmartPoint>();
            var order=new List<SmartPoint>();
            var presentation=new Dictionary<string,string>();
            XElement root=null;
            foreach (var pt in Children(data,"ptLst"))
            {
                string id=Attr(pt,"modelId"),kind=Attr(pt,"type")??"node";
                if (id==null) continue;
                var props=Child(pt,"prSet");
                if (kind=="doc") root=props;
                if (kind=="pres" && Attr(props,"presAssocID")!=null) presentation[id]=Attr(props,"presAssocID");
                if (kind!="node" && kind!="asst") continue;
                if (nodes.Count>=10000) throw new InvalidDataException("SmartArt の項目数が上限を超えています。");
                var p=new SmartPoint {Id=id,Source=pt};
                nodes[id]=p;order.Add(p);
            }
            foreach (var edge in Children(data,"cxnLst"))
            {
                string source=Attr(edge,"srcId"),dest=Attr(edge,"destId"),kind=Attr(edge,"type")??"parOf";
                if (source==null || dest==null) continue;
                SmartPoint n;
                if (kind=="presOf" && nodes.ContainsKey(source)) presentation[dest]=source;
                if (kind=="parOf" && nodes.TryGetValue(dest,out n))
                {
                    if (n.Parent!=null && nodes.ContainsKey(source)) { n.Links.Add(nodes[source]);continue; }
                    n.Parent=nodes.ContainsKey(source) ? source : null;
                    n.Order=(int)Number(edge,"srcOrd");
                }
                else if (kind!="presOf" && kind!="presParOf" && nodes.TryGetValue(dest,out n) && nodes.ContainsKey(source))
                    n.Links.Add(nodes[source]);
            }

            XElement layout=null,colors=null;
            string style=Attr(root,"loTypeId")+"|"+Attr(root,"qsTypeId")+"|"+Attr(root,"csTypeId");
            foreach (string key in new[]{"lo","qs","cs"})
            {
                string file=Related(part,Attr(ids,key));
                if (file==null) continue;
                var def=Part(file);
                if (key=="lo") layout=def;
                if (key=="cs") colors=def;
                style+="|"+Attr(def,"uniqueId");
                if (key=="cs") style+="|"+String.Join(",",def.Descendants()
                    .Where(e=>e.Name.LocalName.EndsWith("Clr",StringComparison.Ordinal)).Select(e=>Attr(e,"val")));
            }
            var plan=SmartPlan.Read(layout,Attr(root,"loTypeId"),colors);
            var diagram=new SmartDiagram { Style=style+"|"+plan.Signature,
                Frame=new FlowNode { World=world,W=rect.Width,H=rect.Height } };
            string rid=Attr(Find(data,"dataModelExt"),"relId");
            string path=Related(part,rid);
            if (path==null || path==dataPath || !path.Contains("/drawing")) path=Related(dataPath,rid);
            if (path!=null && !path.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)) path=null;
            if (path==null)
            {
                var candidates=Links(dataPath).Values
                    .Where(f=>f.Contains("/diagrams/drawing") && zip.GetEntry(f)!=null).Distinct().ToArray();
                if (candidates.Length==0 && rid!=null)
                    candidates=Links(part).Values.Where(f=>f.Contains("/diagrams/drawing") &&
                        zip.GetEntry(f)!=null).Distinct().ToArray();
                if (candidates.Length==1) path=candidates[0];
            }
            int first=drawings.Count;
            if (path!=null)
            {
                var tree=Find(Part(path),"spTree");
                if (tree!=null)
                {
                    var group=Child(Child(tree,"grpSpPr"),"xfrm");
                    var origin=Child(group,"chOff");
                    var extent=Child(group,"chExt");
                    float w=Emu(extent,"cx"),h=Emu(extent,"cy");
                    var nested=world.ThenChild(Transform2D.ScaleAt(0,0,w>0 ? rect.Width/w : 1,h>0 ? rect.Height/h : 1))
                        .ThenChild(Transform2D.ScaleAt(-Emu(origin,"x"),-Emu(origin,"y")));
                    // The drawing often repeats cNvPr id="0". Scope IDs to the
                    // graphic frame and link presentation shapes via presOf.
                    var bind=new Dictionary<string,SmartPoint>();
                    var claimed=new HashSet<string>();
                    var aliases=new Dictionary<string,string>();
                    int serial=0;
                    foreach (var shape in tree.Descendants().Where(ArtElement).ToArray())
                    {
                        if (shape.Name.LocalName=="sp")
                        {
                            var size=Child(Child(Child(shape,"spPr"),"xfrm"),"ext");
                            if (Emu(size,"cx")<=0 || Emu(size,"cy")<=0) { shape.Remove(); continue; }
                        }
                        var info=Child(shape.Elements().FirstOrDefault(e=>e.Name.LocalName.StartsWith("nv",StringComparison.Ordinal)),"cNvPr");
                        string key=Attr(shape,"modelId")??"",mapped;
                        if (presentation.TryGetValue(key,out mapped)) key=mapped;
                        string uid=scope+"visual/"+(++serial);
                        SmartPoint pt;
                        if (nodes.TryGetValue(key,out pt) && shape.Name.LocalName=="sp" &&
                            Child(Child(shape,"spPr"),"xfrm")!=null && claimed.Add(key))
                        {
                            uid=scope+key;
                            SmartContent(shape,pt.Source);
                            bind[uid]=pt;
                        }
                        if (info==null)
                        {
                            info=new XElement("cNvPr");
                            shape.AddFirst(new XElement("nvSpPr",info));
                        }
                        var original=Attr(info,"id");
                        if (original!=null && original!="0") aliases[original]=uid;
                        info.SetAttributeValue("id",uid);
                        info.SetAttributeValue("name","");
                    }
                    foreach (var end in tree.Descendants().Where(e=>e.Name.LocalName=="stCxn" || e.Name.LocalName=="endCxn"))
                    {
                        string key;
                        if (aliases.TryGetValue(Attr(end,"id")??"",out key)) end.SetAttributeValue("id",key);
                    }
                    foreach (var child in tree.Elements().Where(ArtElement))
                        ReadArt(sheet,path,child,null,nested,drawings,depth+1);
                    foreach (var kv in bind)
                    {
                        FlowNode n;
                        if (sheet.Ids.TryGetValue(kv.Key,out n)) kv.Value.Visual=n;
                    }
                }
            }
            var missing=order.Where(n=>n.Visual==null).ToList();
            if (drawings.Count>first)
            {
                // A cache without model IDs can still contain the exact text.
                var bound=new HashSet<FlowNode>(order.Where(p=>p.Visual!=null).Select(p=>p.Visual));
                var labels=drawings.Skip(first).Where(d=>d.Shape!=null && !bound.Contains(d.Shape) && d.Shape.Text!="")
                    .Select(d=>d.Shape).GroupBy(s=>s.Text).ToDictionary(g=>g.Key,g=>new Queue<FlowNode>(g));
                foreach (var item in missing)
                {
                    Queue<FlowNode> queue;
                    if (labels.TryGetValue(SmartText(Child(item.Source,"t")),out queue) && queue.Count>0) item.Visual=queue.Dequeue();
                }
                missing=missing.Where(n=>n.Visual==null && SmartText(Child(n.Source,"t"))!="").ToList();
            }
            if (missing.Count>0)
                SmartLayout(sheet,scope,rect,world,missing,nodes,drawings,drawings.Count==first,plan);
            foreach (var point in order)
            {
                if (point.Visual==null) continue;
                var visual=point.Visual;
                visual.Diagram=diagram;
                visual.SmartOrder=point.Order;
                var settings=Child(point.Source,"prSet");
                visual.Manual=String.Join("/",new[]{"custLinFactX","custLinFactY","custScaleX","custScaleY","custAng"}
                    .Select(k=>Attr(settings,k)));
                visual.ModelKind=Attr(Child(Child(point.Source,"spPr"),"prstGeom"),"prst");
                diagram.Members.Add(visual);
                if (point.Links.Count!=0) visual.Relations=point.Links.Where(a=>a.Visual!=null).Select(a=>a.Visual).ToList();
                if (point.Parent!=null) point.Visual.SmartParent=nodes[point.Parent].Visual;
            }
            for (int i=first;i<drawings.Count;i++)
            {
                var shape=drawings[i].Shape;
                if (shape==null || shape.GuideLine) continue;
                shape.Smart=true;
                if (shape.Diagram==null && diagram.Members.Count==0)
                {
                    shape.Diagram=diagram;
                    diagram.Members.Add(shape);
                }
            }
        }

    }
}
