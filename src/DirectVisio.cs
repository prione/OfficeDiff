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
        // Visio uses inches and places the origin at the lower left.
        sealed class DiagramShape
        {
            public float X,Y,W,H,LocalX,LocalY,Angle,Size = 10;
            public Color Ink = Color.Black, Stroke = Color.DimGray, Fill = Color.Transparent;
            public string Caption, Image, Id;
            public byte[] Bitmap;
            public bool Ellipse, Bold, Group;
            public List<PointF> Points = new List<PointF>();
        }

        static string VisioCell(XElement x,string name)
        {
            if (x == null) return null;
            return Attr(x.Elements().FirstOrDefault(c => c.Name.LocalName == "Cell" && Attr(c,"N")==name),"V");
        }

        static float Measure(XElement x,string name,float fallback = 0)
        {
            float v;
            return Single.TryParse(VisioCell(x,name),System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,out v) && Math.Abs(v)<100000 ? v : fallback;
        }

        static Color ShapeColor(string value,Color fallback)
        {
            if (value == "0") return Color.Black;
            if (value == "1") return Color.White;
            return value != null && value.StartsWith("#") ? Ink(value.Substring(1),fallback) : fallback;
        }

        void VisioPages()
        {
            const string index = "visio/pages/pages.xml";
            foreach (var page in Part(index).Elements().Where(x=>x.Name.LocalName=="Page"))
            {
                string part = Resolve(index,Relationship(Find(page,"Rel")));
                PageIdentity(Attr(page,"ID"),part);
                var sheet = Find(page,"PageSheet");
                float width = Measure(sheet,"PageWidth",8.5f), height = Measure(sheet,"PageHeight",11);
                string title = Attr(page,"Name") ?? Attr(page,"NameU");
                views.Add(frame => {
                    var items = new List<DiagramShape>();
                    var pageData=Part(part);
                    ReadShapes(Child(pageData,"Shapes")??Find(pageData,"Shapes"),part,items,0,0,0);
                    frame.Label = title;
                    DrawDiagram(frame,width,height,items);
                    ReadConnections(frame.Tile.Index.Flow,Child(pageData,"Connects"));
                });
            }
        }

        // Visio stores glue separately from the visible path. Use the
        // page-local IDs once all potential targets have been registered.
        void ReadConnections(FlowSheet sheet,XElement connects)
        {
            if (connects==null) return;
            foreach (var c in connects.Elements())
            {
                stop.ThrowIfCancellationRequested();
                string end=Attr(c,"FromCell"),id=Attr(c,"FromSheet"),target=Attr(c,"ToSheet");
                FlowNode node;
                if (id==null || target==null || !sheet.Ids.TryGetValue(id,out node)) continue;
                if (end=="BeginX") { node.Start=target;node.StartSite=Attr(c,"ToCell"); }
                if (end=="EndX") { node.End=target;node.EndSite=Attr(c,"ToCell"); }
            }
        }

        void ReadShapes(XElement root,string part,List<DiagramShape> items,float offsetX,float offsetY,int level)
        {
            if (root == null) return;
            if (level > 32) throw new InvalidDataException("図形の入れ子が深すぎます。");
            foreach (var node in root.Elements().Where(x => x.Name.LocalName=="Shape" && Attr(x,"Del")!="1"))
            {
                stop.ThrowIfCancellationRequested();
                var item = new DiagramShape {
                    Id=Attr(node,"ID"),
                    X=offsetX+Measure(node,"PinX"), Y=offsetY+Measure(node,"PinY"),
                    W=Measure(node,"Width"), H=Measure(node,"Height"),
                    Angle=Measure(node,"Angle"), Group=Attr(node,"Type")=="Group",
                    Stroke=ShapeColor(VisioCell(node,"LineColor"),Color.DimGray),
                    Fill=ShapeColor(VisioCell(node,"FillForegnd"),Color.Transparent)
                };
                item.LocalX=Measure(node,"LocPinX",item.W/2);
                item.LocalY=Measure(node,"LocPinY",item.H/2);
                var caption=node.Elements().FirstOrDefault(x=>x.Name.LocalName=="Text");
                if (caption!=null) item.Caption=caption.Value;
                foreach (var section in node.Elements().Where(x=>x.Name.LocalName=="Section"))
                {
                    if (Attr(section,"N")=="Character")
                    {
                        var run=Find(section,"Row");
                        item.Ink=ShapeColor(VisioCell(run,"Color"),Color.Black);
                        item.Size=Measure(run,"Size",10f/72)*72;
                        item.Bold=((int)Measure(run,"Style")&1)!=0;
                    }
                    if (Attr(section,"N")!="Geometry" || VisioCell(section,"NoShow")=="1") continue;
                    if (VisioCell(section,"NoFill")=="1") item.Fill=Color.Transparent;
                    if (VisioCell(section,"NoLine")=="1") item.Stroke=Color.Transparent;
                    foreach (var row in section.Elements().Where(x=>x.Name.LocalName=="Row"))
                    {
                        string type=Attr(row,"T") ?? "";
                        if (type=="Ellipse") item.Ellipse=true;
                        if (!type.EndsWith("To",StringComparison.Ordinal)) continue;
                        bool rel=type.StartsWith("Rel",StringComparison.Ordinal);
                        item.Points.Add(new PointF(Measure(row,"X")*(rel?item.W:1),Measure(row,"Y")*(rel?item.H:1)));
                    }
                }
                if (VisioCell(node,"FillPattern")=="0") item.Fill=Color.Transparent;
                if (VisioCell(node,"LinePattern")=="0") item.Stroke=Color.Transparent;
                var data=node.Elements().FirstOrDefault(x=>x.Name.LocalName=="ForeignData");
                if (data!=null) item.Image=Resolve(part,Relationship(Find(data,"Rel")));
                items.Add(item);
                ReadShapes(node.Elements().FirstOrDefault(x=>x.Name.LocalName=="Shapes"),part,items,
                    item.X-item.LocalX,item.Y-item.LocalY,level+1);
            }
        }

        void DrawDiagram(PageFrame frame,float width,float height,List<DiagramShape> shapes)
        {
            if (width<=0 || height<=0) throw new InvalidDataException("図面のサイズが不正です。");
            float unit = Math.Min(72,4500/Math.Max(width,height));
            var art=PageArt(frame,Math.Max(50,width*unit),Math.Max(50,height*unit));
            using (var canvas = new QuickCanvas(frame,art.PageSize.Width,art.PageSize.Height))
            {
                foreach (var shape in shapes)
                {
                    stop.ThrowIfCancellationRequested();
                    float x=(shape.X-shape.LocalX)*unit, y=(height-shape.Y+shape.LocalY-shape.H)*unit;
                    if (shape.W<0) x+=shape.W*unit;
                    if (shape.H<0) y+=shape.H*unit;
                    var rect=new RectangleF(x,y,Math.Max(.01f,Math.Abs(shape.W)*unit),Math.Max(.01f,Math.Abs(shape.H)*unit));
                    float size=Math.Max(5,Math.Min(96,shape.Size*unit/72));
                    string caption=(shape.Caption??"").TrimEnd('\0','\r','\n').Replace("\r","");
                    bool track=true;
                    if (shape.Bitmap!=null) DrawBitmap(canvas,shape.Bitmap,rect);
                    else if (shape.Image!=null) ImageAt(canvas,shape.Image,rect);
                    else if (!shape.Group)
                    {
                        if (shape.Points.Count<2)
                        {
                            shape.Points.AddRange(new[] {new PointF(),new PointF(shape.W,0),
                                new PointF(shape.W,shape.H),new PointF(0,shape.H),new PointF()});
                        }
                        float cos=(float)Math.Cos(shape.Angle), sin=(float)Math.Sin(shape.Angle);
                        var points=shape.Points.Select(p => {
                            float dx=p.X-shape.LocalX,dy=p.Y-shape.LocalY;
                            return new PointF((shape.X+dx*cos-dy*sin)*unit,(height-shape.Y-dx*sin-dy*cos)*unit);
                        }).ToArray();
                        // Keep vector attributes separate from the image layer. A
                        // transparent text box can move even when it draws no path.
                        var bounds=shape.Ellipse ? rect : RectangleF.FromLTRB(points.Min(p=>p.X),points.Min(p=>p.Y),
                            points.Max(p=>p.X),points.Max(p=>p.Y));
                        var sheet=art.Index.Flow;
                        var node=new FlowNode { Sheet=sheet, Id=shape.Id, Order=sheet.Nodes.Count,
                            Kind=shape.Ellipse ? "ellipse" : "polyline", Fill=shape.Fill, Stroke=shape.Stroke,
                            W=bounds.Width,H=bounds.Height, World=Transform2D.ScaleAt(bounds.X,bounds.Y),
                            Angle=shape.Angle,Text=caption };
                        if (caption.Length>0)
                        {
                            node.Runs=new List<FlowRun> { new FlowRun {Text=caption,Size=(float)Math.Round(size,2),
                                Bold=shape.Bold, Ink=shape.Ink} };
                            track=false;
                        }
                        if (!shape.Ellipse)
                        {
                            var contour=new Contour();
                            contour.Figures.Add(points.Select(p=>new PointF(p.X-bounds.X,p.Y-bounds.Y)).ToArray());
                            node.Paths=new List<Contour> { contour };
                            if (points[0]!=points[points.Length-1] && shape.Fill.A==0 && shape.Stroke.A!=0)
                                node.Route=contour.Figures[0];
                        }
                        Register(node);
                        art.Drawings.Add(new SheetDrawing {Shape=node,Bounds=node.Bounds});
                        canvas.Path(points,shape.Stroke,shape.Fill,shape.Ellipse,rect);
                    }
                    if (caption.Length==0) continue;
                    string[] lines=caption.Split('\n');
                    float lineY=y+Math.Max(0,(rect.Height-lines.Length*size*1.2f)/2);
                    foreach (string line in lines)
                    {
                        canvas.Run(line,x+1,lineY,Math.Max(x+12,rect.Right),size,shape.Bold,shape.Ink,track);
                        lineY+=size*1.2f;
                    }
                }
            }
        }
    }
}
