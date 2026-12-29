using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // Local coordinates are points. Keep group transforms as values, without
        // allocating a GDI object or a bitmap until the tile is actually opened.
        internal struct Transform2D
        {
            public double A,B,C,D,X,Y;

            public static Transform2D ScaleAt(double x,double y,double sx=1,double sy=1)
            {
                return new Transform2D { A=sx,D=sy,X=x,Y=y };
            }

            public Transform2D ThenChild(Transform2D child)
            {
                return new Transform2D {
                    A=A*child.A+C*child.B, B=B*child.A+D*child.B,
                    C=A*child.C+C*child.D, D=B*child.C+D*child.D,
                    X=X+A*child.X+C*child.Y, Y=Y+B*child.X+D*child.Y
                };
            }

            public PointF Map(double x,double y)
            {
                return new PointF((float)(X+x*A+y*C),(float)(Y+x*B+y*D));
            }

            public Transform2D Place(RectangleF r,float angle,bool flipX,bool flipY)
            {
                double rad=angle*Math.PI/180, cos=Math.Cos(rad), sin=Math.Sin(rad);
                var rotate=new Transform2D { A=cos,B=sin,C=-sin,D=cos };
                double w=r.Width*.5,h=r.Height*.5,sx=flipX ? -1 : 1,sy=flipY ? -1 : 1;
                return ThenChild(ScaleAt(r.X+w,r.Y+h)).ThenChild(rotate)
                    .ThenChild(ScaleAt(-sx*w,-sy*h,sx,sy));
            }
        }

        internal sealed class FlowSheet
        {
            public readonly List<FlowNode> Nodes=new List<FlowNode>();
            public readonly Dictionary<string,FlowNode> Ids=new Dictionary<string,FlowNode>();
            public FlowPairs Pairs;
            public int DiagramCount;
            public bool Binary,Page;
            public List<DocumentGrid> Tables;
            public float RowHeight;
        }

        internal sealed class FlowNode
        {
            public string CellSpan;
            public string Id,Name,Kind,Text="",Start,End,StartSite,EndSite;
            public bool Connector,Group,Picture,FlipX,FlipY,Smart,GuideLine;
            public FlowNode SmartParent;
            public int SmartOrder;
            public Action Details;
            public void Materialize()
            {
                if (Details==null) return;
                Details();
                Details=null;
            }
            public SmartDiagram Diagram;
            public bool Generated,AutoFill;
            public float Taper;
            public string Manual,ModelKind;
            public List<FlowNode> Relations;
            public int Order;
            public float Angle,W,H;
            public Transform2D World;
            public RectangleF Bounds;
            public FlowSheet Sheet;
            public Color Fill,Stroke,EndFill;
            public float GradientAngle;
            public float Weight;
            public string Dash,Head,Tail,LineStyle,FillStyle,Geometry;
            public PointF[] Route;
            public float[] Adjust;
            public List<Contour> Paths;
            public PointF[] Sites;
            public RectangleF TextBox,DisplayLabel;
            public List<FlowRun> Runs;
            public StringAlignment Horizontal,Vertical;

            public string Label
            {
                get {
                    string s=Text.Trim();
                    if (s.Length==0) s=String.IsNullOrEmpty(Name) ? "図形 "+Id : Name;
                    return s.Length>42 ? s.Substring(0,42)+"…" : s;
                }
            }

            public FlowNode Target(string id)
            {
                FlowNode result;
                return id!=null && Sheet.Ids.TryGetValue(id,out result) ? result : null;
            }
        }

        internal sealed class FlowRun
        {
            public string Text;
            public float Size;
            public bool Bold;
            public Color Ink;
        }

        static XElement Child(XElement node,string tag)
        {
            return node==null ? null : node.Elements().FirstOrDefault(e=>e.Name.LocalName==tag);
        }

        static bool On(XElement node,string attr)
        {
            string v=Attr(node,attr);
            return v=="1" || v=="true" || v=="on";
        }

        static float Emu(XElement node,string attr)
        {
            return Number(node,attr)/12700f;
        }

        static float Marker(XElement marker,string axis,int unit)
        {
            // Offsets are signed and sheet positions can exceed Int32 EMUs.
            return ((long?)Child(marker,axis)??0)*unit+((long?)Child(marker,axis+"Off")??0)/12700f;
        }

        // BIFF stores fractions of cells. Absolute OOXML anchors store offsets
        // in EMU, but also provide the physical extent of the same object.
        // Estimate the original pitch before mapping to our fixed display grid.
        static float Pitch(XElement from,XElement to,XElement xf,string axis,string dimension,float fallback)
        {
            long first=(long?)Child(from,axis)??0, last=(long?)Child(to,axis)??0;
            float start=Emu(Child(xf,"off"),dimension);
            float extent=Emu(Child(xf,"ext"),"c"+dimension);
            float a=EmuValue(Child(from,axis+"Off")),b=EmuValue(Child(to,axis+"Off"));
            float pitch=last>first ? (extent+a-b)/(last-first) :
                fallback>0 ? fallback : first>0 ? (start-a)/first : 0;
            // Reject stale transforms and offsets outside the inferred cell.
            return pitch>=1 && pitch<=500 && a>=0 && b>=0 && Math.Max(a,b)<=pitch+.1f ? pitch : 0;
        }

        static float EmuValue(XElement value) { return ((long?)value??0)/12700f; }

        static RectangleF AnchorBox(XElement anchor,XElement xf,float rowHeight=0)
        {
            var from=Child(anchor,"from");
            var to=Child(anchor,"to");
            var pos=Child(anchor,"pos")??Child(xf,"off");
            var ext=Child(anchor,"ext")??Child(xf,"ext");
            float x=from!=null ? Marker(from,"col",CellWidth) : Emu(pos,"x");
            float y=from!=null ? Marker(from,"row",CellHeight) : Emu(pos,"y");
            if (to==null) return new RectangleF(x,y,Emu(ext,"cx"),Emu(ext,"cy"));
            float right=Marker(to,"col",CellWidth),bottom=Marker(to,"row",CellHeight);
            if (from!=null && xf!=null && Attr(anchor,"editAs")=="absolute" && Number(xf,"rot")==0 &&
                Child(xf,"ext")!=null && Child(xf,"off")!=null)
            {
                float dx=Pitch(from,to,xf,"col","x",0),dy=Pitch(from,to,xf,"row","y",rowHeight);
                if (dx>0)
                {
                    x+=EmuValue(Child(from,"colOff"))*(CellWidth/dx-1);
                    right+=EmuValue(Child(to,"colOff"))*(CellWidth/dx-1);
                }
                if (dy>0)
                {
                    y+=EmuValue(Child(from,"rowOff"))*(CellHeight/dy-1);
                    bottom+=EmuValue(Child(to,"rowOff"))*(CellHeight/dy-1);
                }
            }
            return RectangleF.FromLTRB(x,y,right,bottom);
        }

        static bool ArtElement(XElement node)
        {
            switch (node.Name.LocalName)
            {
                case "graphicFrame": return Find(node,"relIds")!=null;
                case "sp": case "cxnSp": case "grpSp": case "pic": return true;
                default: return false;
            }
        }

        static void FinishArt(Tile tile)
        {
            if (tile.Drawings==null) return;
            foreach (var item in tile.Drawings) if (item.Shape!=null) item.Shape.Materialize();
        }

        IEnumerable<XElement> Anchors(string part,bool preview)
        {
            if (Entry(part).Length>32*1024*1024) throw new InvalidDataException("図形データが上限を超えています。");
            using (var reader=StreamXml(zip.GetEntry(part).Open()))
            {
                int count=0;
                reader.MoveToContent();
                if (reader.IsEmptyElement) yield break;
                reader.Read();
                while (!reader.EOF)
                {
                    stop.ThrowIfCancellationRequested();
                    if (reader.NodeType==XmlNodeType.Element && reader.Depth==1)
                    {
                        yield return (XElement)XNode.ReadFrom(reader);
                        if (preview && ++count>=32) yield break;
                    }
                    else reader.Read();
                }
            }
        }

        IEnumerable<SheetDrawing> SheetArt(IndexedSheet index,string part,bool preview)
        {
            var sheet=index.Flow??(index.Flow=new FlowSheet { Binary=IsBinary });
            if (index.Store!=null) sheet.RowHeight=index.Store.RowHeight;
            var drawings=new List<SheetDrawing>();
            foreach (var entry in Anchors(part,preview))
            {
                stop.ThrowIfCancellationRequested();
                var anchor=entry.Name.LocalName=="AlternateContent" ?
                    entry.Descendants().FirstOrDefault(x=>x.Name.LocalName.EndsWith("Anchor",StringComparison.Ordinal))??entry : entry;
                var element=anchor.Elements().FirstOrDefault(ArtElement);
                if (element==null)
                {
                    // AlternateContent and older exports may wrap the element.
                    element=anchor.Descendants().FirstOrDefault(ArtElement);
                    if (element==null)
                    {
                        string id=Attr(Find(anchor,"blip"),"embed")??Attr(Find(anchor,"imageData")??Find(anchor,"imagedata"),"id");
                        if (id!=null) drawings.Add(new SheetDrawing { Bounds=AnchorBox(anchor,null),Path=Resolve(part,id) });
                        continue;
                    }
                }
                ReadArt(sheet,part,element,anchor,Transform2D.ScaleAt(0,0),drawings,0,!preview && index.Store!=null);
            }
            foreach (var d in drawings) QuickCanvas.ResolveWire(d);
            return drawings;
        }

        Tile PageArt(PageFrame frame,float width,float height)
        {
            return frame.Tile=new Tile { PageSize=new SizeF(width,height),
                Index=new IndexedSheet {Flow=new FlowSheet {Binary=IsBinary,Page=true}}, Drawings=new List<SheetDrawing>() };
        }

        void PaintDrawing(QuickCanvas canvas,SheetDrawing drawing)
        {
            QuickCanvas.ResolveWire(drawing);
            if (drawing.Path!=null) ImageAt(canvas,drawing.Path,drawing.Bounds);
            else canvas.Flow(drawing.Shape,0,0);
        }

        void DrawPageArt(QuickCanvas canvas,Tile art,string part,XElement shape,Transform2D parent)
        {
            var items=new List<SheetDrawing>();
            ReadArt(art.Index.Flow,part,shape,null,parent,items,0);
            foreach (var d in items)
            {
                art.Drawings.Add(d);
                PaintDrawing(canvas,d);
            }
        }

        static void Register(FlowNode shape)
        {
            var sheet=shape.Sheet;
            if (sheet.Nodes.Count>=100000) throw new InvalidDataException("図形数が上限を超えています。");
            var world=shape.World;
            var r=new SizeF(shape.W,shape.H);
            var corner=world.Map(r.Width*.5,r.Height*.5);
            float dx=(float)(Math.Abs(world.A*r.Width)+Math.Abs(world.C*r.Height))*.5f;
            float dy=(float)(Math.Abs(world.B*r.Width)+Math.Abs(world.D*r.Height))*.5f;
            if (!(Math.Abs(corner.X)<1e8 && Math.Abs(corner.Y)<1e8 && dx<1e8 && dy<1e8))
                throw new InvalidDataException("図形の座標が範囲外です。");
            // Horizontal and vertical connectors have a zero extent on one axis.
            dx=Math.Max(.5f,dx);
            dy=Math.Max(.5f,dy);
            shape.Bounds=new RectangleF(corner.X-dx,corner.Y-dy,2*dx,2*dy);
            sheet.Nodes.Add(shape);
            if (shape.Id!=null) sheet.Ids[shape.Id]=shape;
        }

        void ReadArt(FlowSheet sheet,string part,XElement node,XElement anchor,Transform2D parent,
            List<SheetDrawing> drawings,int depth,bool lazy=false)
        {
            stop.ThrowIfCancellationRequested();
            if (depth>48 || sheet.Nodes.Count>=100000) throw new InvalidDataException("図形の階層または数が上限を超えています。");
            string tag=node.Name.LocalName;
            if (tag=="graphicFrame")
            {
                ReadSmartArt(sheet,part,node,anchor,parent,drawings,depth);
                return;
            }
            bool group=tag=="grpSp";
            var nv=node.Elements().FirstOrDefault(e=>e.Name.LocalName.StartsWith("nv",StringComparison.Ordinal));
            var info=Child(nv,"cNvPr");
            if (On(info,"hidden")) return;
            var pr=Child(node,group ? "grpSpPr" : "spPr");
            var xf=Child(pr,"xfrm");
            var r=AnchorBox(anchor,xf,sheet.RowHeight);
            bool fx=On(xf,"flipH"), fy=On(xf,"flipV");
            if (r.Width<0) { r.X+=r.Width; r.Width=-r.Width; fx=!fx; }
            if (r.Height<0) { r.Y+=r.Height; r.Height=-r.Height; fy=!fy; }
            float rotation=(Number(xf,"rot")/60000f%360+360)%360;
            var world=parent.Place(r,rotation,fx,fy);
            var preset=Child(pr,"prstGeom");
            string kind=Attr(preset,"prst")??(Child(pr,"custGeom")!=null ? "custom" :
                tag=="cxnSp" ? "straightConnector1" : group ? "group" : tag=="pic" ? "picture" : "rect");
            var shape=new FlowNode {
                Sheet=sheet,Id=Attr(info,"id"),Name=Attr(info,"name"),Kind=kind,
                Connector=tag=="cxnSp",Group=group,Picture=tag=="pic",Order=sheet.Nodes.Count,
                W=r.Width,H=r.Height,World=world,Angle=rotation,FlipX=fx,FlipY=fy
            };
            Register(shape);
            if (group)
            {
                var childOrigin=Child(xf,"chOff");
                var childExtent=Child(xf,"chExt");
                float w=Emu(childExtent,"cx"),h=Emu(childExtent,"cy");
                var nested=world.ThenChild(Transform2D.ScaleAt(0,0,w>0 && r.Width>0 ? r.Width/w : 1,
                    h>0 && r.Height>0 ? r.Height/h : 1)).ThenChild(Transform2D.ScaleAt(-Emu(childOrigin,"x"),-Emu(childOrigin,"y")));
                foreach (var child in node.Elements().Where(ArtElement))
                    ReadArt(sheet,part,child,null,nested,drawings,depth+1,lazy);
                return;
            }
            var drawing=new SheetDrawing { Bounds=shape.Bounds,Shape=shape };
            if (shape.Picture)
            {
                var id=Attr(Find(node,"blip"),"embed");
                if (id==null) return;
                drawing.Path=Resolve(part,id);
            }
            else
            {
                var start=Find(nv,"stCxn");
                var end=Find(nv,"endCxn");
                shape.Start=Attr(start,"id"); shape.StartSite=Attr(start,"idx");
                shape.End=Attr(end,"id"); shape.EndSite=Attr(end,"idx");
                // Resolve geometry needed for extents/connector sites immediately.
                // Keep only a bounded number of detached anchors for late styling.
                if (lazy && tag=="sp" && kind!="custom" && !kind.Contains("Connector") &&
                    kind!="line" && kind!="lineInv" && sheet.Nodes.Count<=8192 &&
                    (shape.Bounds.Left>=Columns*CellWidth || shape.Bounds.Top>=Rows*CellHeight))
                {
                    shape.Text=SmartText(Child(node,"txBody"));
                    shape.Details=()=>{ ReadFlowStyle(node,pr,shape); ReadFlowGeometry(pr,preset,shape); };
                }
                else
                {
                    ReadFlowStyle(node,pr,shape);
                    ReadFlowGeometry(pr,preset,shape);
                }
                drawing.Bounds=shape.Bounds;
            }
            drawings.Add(drawing);
        }
    }
}
