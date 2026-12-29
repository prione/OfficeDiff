using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // FONT indices skip 4. PALETTE starts at index 8, after the fixed colors.
        sealed class LegacyFonts
        {
            readonly List<byte[]> fonts=new List<byte[]>();
            readonly Dictionary<int,Color> colors=new Dictionary<int,Color>();
            static readonly Color[] fixedColors={Color.Black,Color.White,Color.Red,Color.Lime,Color.Blue,Color.Yellow,Color.Magenta,Color.Cyan};
            public void Read(int tag,byte[] b)
            {
                if (tag==0x31) { if (fonts.Count==4) fonts.Add(null); fonts.Add(b); }
                else for (int p=2;p+4<=b.Length;p+=4)
                    colors[8+p/4]=Color.FromArgb(b[p],b[p+1],b[p+2]);
            }
            Color Lookup(int i,Color fallback)
            {
                Color value;
                return colors.TryGetValue(i,out value) ? value : i>=0 && i<16 ? fixedColors[i%8] : fallback;
            }
            public Color ColorRef(int v,Color fallback)
            {
                if ((v&0x09000000)!=0) return Lookup(v&65535,fallback);
                if ((v&0x14000000)!=0) return fallback;
                return Color.FromArgb(v&255,(v>>8)&255,(v>>16)&255);
            }
            public FlowRun Run(string text,int id)
            {
                var b=id<fonts.Count ? fonts[id] : null;
                if (b==null || b.Length<8) return new FlowRun { Text=text,Size=11,Ink=Color.Black };
                return new FlowRun { Text=text,Size=Math.Min(144,Math.Max(4,BitConverter.ToUInt16(b,0)/20f)),
                    Ink=Lookup(BitConverter.ToUInt16(b,4),Color.Black),Bold=BitConverter.ToUInt16(b,6)>=600 };
            }
        }

        // The BIFF TxO record follows its OfficeArtClientTextbox. Its CONTINUEs
        // carry character chunks (with independent encodings), then font runs.
        sealed class LegacyText
        {
            readonly int length,bytes,align;
            readonly StringBuilder text=new StringBuilder();
            readonly List<byte> runs=new List<byte>();
            public LegacyText(byte[] b)
            {
                align=BitConverter.ToUInt16(b,0);
                length=BitConverter.ToUInt16(b,10);
                bytes=BitConverter.ToUInt16(b,12);
            }
            public bool Complete { get { return text.Length>=length && runs.Count>=bytes; } }
            public void Continue(byte[] data)
            {
                if (data.Length==0) return;
                if (text.Length<length)
                {
                    bool wide=(data[0]&1)!=0;
                    int n=Math.Min(length-text.Length,(data.Length-1)/(wide ? 2 : 1));
                    for (int i=0;i<n;i++) text.Append(wide ? (char)BitConverter.ToUInt16(data,1+2*i) : (char)data[1+i]);
                }
                else if (runs.Count<bytes) runs.AddRange(data.Take(bytes-runs.Count));
            }
            public void Set(FlowNode node,LegacyFonts fonts)
            {
                int x=(align>>1)&7,y=(align>>4)&7;
                node.Horizontal=x==1 ? StringAlignment.Near : x==3 ? StringAlignment.Far : StringAlignment.Center;
                node.Vertical=y==1 ? StringAlignment.Near : y==3 ? StringAlignment.Far : StringAlignment.Center;
                node.Text=text.ToString();
                node.Runs=new List<FlowRun>();
                var data=runs.ToArray();
                int start=0,font=0;
                for (int p=0;p+8<=data.Length;p+=8)
                {
                    int at=BitConverter.ToUInt16(data,p);
                    if (at<start || at>text.Length) continue;
                    if (at>start) node.Runs.Add(fonts.Run(node.Text.Substring(start,at-start),font));
                    font=BitConverter.ToUInt16(data,p+2);
                    start=at;
                }
                if (start<text.Length) node.Runs.Add(fonts.Run(node.Text.Substring(start),font));
            }
        }

        sealed partial class LegacyLayer
        {
            readonly List<byte[]> images;
            readonly LegacyFonts fonts;
            readonly Dictionary<int,LegacyText> texts;
            public readonly FlowSheet Flow=new FlowSheet { Binary=true };
            public readonly List<SheetDrawing> Items=new List<SheetDrawing>();
            public readonly List<PlacedImage> Pictures=new List<PlacedImage>();
            readonly List<int> connectors=new List<int>();
            byte[] data;
            int U(int p) { return BitConverter.ToUInt16(data,p); }
            int I(int p) { return BitConverter.ToInt32(data,p); }

            public LegacyLayer(List<byte[]> images,LegacyFonts fonts,Dictionary<int,LegacyText> texts)
            { this.images=images; this.fonts=fonts; this.texts=texts; }

            public void Parse(byte[] bytes,int length)
            {
                data=bytes;
                Container(0,length,Transform2D.ScaleAt(0,0),0);
                // Solver rules are outside the group and can point to later shapes.
                foreach (int p in connectors)
                {
                    FlowNode n;
                    if (!Flow.Ids.TryGetValue(I(p+12).ToString(),out n)) continue;
                    n.Connector=true;
                    if (I(p+4)>0) { n.Start=I(p+4).ToString(); n.StartSite=I(p+16)<0 ? null : I(p+16).ToString(); }
                    if (I(p+8)>0) { n.End=I(p+8).ToString(); n.EndSite=I(p+20)<0 ? null : I(p+20).ToString(); }
                }
                foreach (var item in Items) QuickCanvas.ResolveWire(item);
                data=null;
                texts.Clear();
            }

            void Container(int p,int end,Transform2D parent,int depth)
            {
                if (depth>40) throw new InvalidDataException("Excel の図形の入れ子が深すぎます。");
                while (p<=end-8)
                {
                    int info=U(p),tag=U(p+2),size=I(p+4);
                    p+=8;
                    if (size<0 || size>end-p) return;
                    if (tag==0xf004) parent=Shape(p,p+size,parent);
                    else if ((info&15)==15) Container(p,p+size,parent,depth+1);
                    else if (tag==0xf007) images.Add(EmbeddedBitmap(data,p,p+size));
                    else if (tag==0xf012 && size>=24) connectors.Add(p);
                    p+=size;
                }
            }

            RectangleF Box(int p)
            { return RectangleF.FromLTRB(I(p),I(p+4),I(p+8),I(p+12)); }

            readonly Dictionary<int,int> values=new Dictionary<int,int>();
            readonly Dictionary<int,ArraySegment<byte>> arrays=new Dictionary<int,ArraySegment<byte>>();
            int Value(int key,int fallback=0)
            { int v; return values.TryGetValue(key,out v) ? v : fallback; }
            bool Flag(int key,int mask,bool fallback)
            {
                int flags=Value(key);
                return (flags&(mask<<16))!=0 ? (flags&mask)!=0 : fallback;
            }
            void Properties(int p,int end,int count)
            {
                int tail=p+count*6;
                if (tail>end) return;
                for (int i=0;i<count;i++,p+=6)
                {
                    int prop=U(p),id=prop&0x3fff,v=I(p+2);
                    if ((prop&0x8000)==0) { values[id]=v;continue; }
                    if (v<0 || v>end-tail) break;
                    // Several writers exclude the six-byte IMsoArray header from op.
                    if (id>=0x145 && id<=0x15f && v<=end-tail-6)
                    {
                        int stride=U(tail+4);
                        if (stride==0xfff0) stride=4;
                        if ((long)stride*U(tail)==v) v+=6;
                    }
                    arrays[id]=new ArraySegment<byte>(data,tail,v);
                    tail+=v;
                }
            }

            static readonly string[] connectorsByType={"straightConnector1","bentConnector2","bentConnector3",
                "bentConnector4","bentConnector5","curvedConnector2","curvedConnector3","curvedConnector4","curvedConnector5"};
            static readonly string[] flowByType={"Process","Decision","InputOutput","PredefinedProcess","InternalStorage",
                "Document","Multidocument","Terminator","Preparation","ManualInput","ManualOperation","Connector",
                "PunchedCard","PunchedTape","SummingJunction","Or","Collate","Sort","Extract","Merge","OfflineStorage",
                "OnlineStorage","MagneticTape","MagneticDisk","MagneticDrum","Display","Delay"};
            static string Preset(int type)
            {
                if (type>=32 && type<=40) return connectorsByType[type-32];
                if (type>=109 && type<=135) return "flowChart"+flowByType[type-109];
                switch (type)
                {
                    case 1: case 202: return "rect";
                    case 2: return "roundRect";
                    case 3: return "ellipse";
                    case 4: return "diamond";
                    case 5: return "triangle";
                    case 6: return "rtTriangle";
                    case 7: return "parallelogram";
                    case 8: return "trapezoid";
                    case 9: return "hexagon";
                    case 10: return "octagon";
                    case 13: return "rightArrow";
                    case 19: return "arc";
                    case 20: return "line";
                    case 22: return "can";
                    case 66: return "leftArrow";
                    case 67: return "downArrow";
                    case 68: return "upArrow";
                    case 69: return "leftRightArrow";
                    case 176: return "flowChartAlternateProcess";
                    case 177: return "flowChartOffpageConnector";
                    default: return "xls"+type;
                }
            }
            static readonly string[] dashes={"solid","sysDash","sysDot","sysDashDot","sysDashDotDot","dot",
                "dash","lgDash","dashDot","lgDashDot","lgDashDotDot"};
            static readonly string[] arrows={"none","triangle","stealth","diamond","oval","arrow"};
            string EndStyle(int key,int dims)
            {
                int kind=Value(key);
                if (kind<=0 || kind>=arrows.Length) return "none";
                Func<int,string> dim=i=>Value(i,1)==0 ? "sm" : Value(i,1)==2 ? "lg" : "med";
                return arrows[kind]+"/"+dim(dims)+"/"+dim(dims+1);
            }
            Transform2D Shape(int p,int end,Transform2D parent)
            {
                values.Clear(); arrays.Clear();
                int id=0,flags=0,type=0;
                var box=RectangleF.Empty;
                var local=RectangleF.Empty;
                LegacyText tx=null;
                bool anchored=false;
                while (p<=end-8)
                {
                    int tag=U(p+2),info=U(p),size=I(p+4);
                    p+=8;
                    if (size<0 || size>end-p) return parent;
                    if (tag==0xf00a && size>=8) { type=info>>4;id=I(p);flags=I(p+4); }
                    else if (tag==0xf00b || tag==0xf121 || tag==0xf122) Properties(p,p+size,info>>4);
                    else if (tag==0xf009 && size>=16) local=Box(p);
                    else if (tag==0xf00f && size>=16) { box=Box(p);anchored=true; }
                    else if (tag==0xf00f && size==8)
                    {
                        box=RectangleF.FromLTRB((short)U(p),(short)U(p+2),(short)U(p+4),(short)U(p+6));
                        anchored=true;
                    }
                    else if (tag==0xf010 && size>=18)
                    {
                        var a=SheetPoint(data,p+2); var b=SheetPoint(data,p+10);
                        box=RectangleF.FromLTRB(a.X,a.Y,b.X,b.Y);anchored=true;
                    }
                    else if (tag==0xf00d) texts.TryGetValue(p+size,out tx);
                    p+=size;
                }
                if (!anchored || (flags&12)!=0 || Flag(0x3bf,2,false)) return parent;
                bool group=(flags&1)!=0,connector=(flags&256)!=0 || (type>=32 && type<=40);
                bool fx=(flags&64)!=0,fy=(flags&128)!=0;
                if (box.Width<0) { box.X+=box.Width;box.Width=-box.Width;fx=!fx; }
                if (box.Height<0) { box.Y+=box.Height;box.Height=-box.Height;fy=!fy; }
                float angle=(Value(4)/65536f%360+360)%360;
                var world=parent.Place(box,angle,fx,fy);
                int pic=Value(0x104);
                var node=new FlowNode { Sheet=Flow,Id=id.ToString(),Kind=Preset(type),Order=Flow.Nodes.Count,
                    Connector=connector,Group=group,Picture=pic>0,World=world,W=box.Width,H=box.Height,
                    Angle=angle,FlipX=fx,FlipY=fy,Geometry="",Adjust=new[]{.5f,.5f,.5f} };
                ArraySegment<byte> name;
                if (arrays.TryGetValue(0x380,out name))
                    node.Name=Encoding.Unicode.GetString(data,name.Offset,name.Count).TrimEnd('\0');
                if (!group)
                {
                    // ChildAnchor uses the group's arbitrary coordinate space,
                    // whereas fonts and strokes are always specified in points.
                    double sx=Math.Sqrt(world.A*world.A+world.B*world.B);
                    double sy=Math.Sqrt(world.C*world.C+world.D*world.D);
                    if (sx>0 && sy>0)
                    {
                        node.W*=(float)sx; node.H*=(float)sy;
                        node.World=world.ThenChild(Transform2D.ScaleAt(0,0,1/sx,1/sy));
                    }
                }
                if (node.Picture) node.Kind="picture";
                Register(node);
                if (group)
                {
                    if (local.Width==0 || local.Height==0) return world;
                    return world.ThenChild(Transform2D.ScaleAt(0,0,box.Width/local.Width,box.Height/local.Height))
                        .ThenChild(Transform2D.ScaleAt(-local.X,-local.Y));
                }
                if (pic>0)
                {
                    if (pic<=images.Count && images[pic-1]!=null)
                    {
                        var image=images[pic-1];
                        Pictures.Add(new PlacedImage { Bounds=node.Bounds,Bytes=image });
                        Items.Add(new SheetDrawing { Bounds=node.Bounds,Bytes=image });
                    }
                    return parent;
                }
                if (tx!=null) tx.Set(node,fonts);
                bool filled=Flag(0x1bf,16,!connector && type!=20 && type!=202);
                node.Fill=filled ? fonts.ColorRef(Value(0x181,0xffffff),Color.White) : Color.Transparent;
                node.FillStyle=Value(0x180)==0 ? "solid" : "xls"+Value(0x180)+"/"+Value(0x183);
                node.Stroke=Flag(0x1ff,8,type!=202) ? fonts.ColorRef(Value(0x1c0),Color.Black) : Color.Transparent;
                node.Weight=Math.Min(100,Math.Max(.1f,Value(0x1cb,12700)/12700f));
                node.LineStyle=(Value(0x1cd)==1 ? "dbl" : "sng")+"/flat/miter";
                int dash=Value(0x1ce);
                node.Dash=dash>=0 && dash<dashes.Length ? dashes[dash] : "solid";
                node.Head=EndStyle(0x1d0,0x1d2);node.Tail=EndStyle(0x1d1,0x1d4);
                for (int k=0;k<3;k++)
                    if (values.ContainsKey(0x147+k))
                    {
                        node.Adjust[k]=Math.Min(100,Math.Max(-100,Value(0x147+k)/21600f));
                        node.Geometry+=k+"="+Value(0x147+k)+"|";
                    }
                if (arrays.ContainsKey(0x145)) Freeform(node);
                Items.Add(new SheetDrawing { Bounds=node.Bounds,Shape=node });
                return parent;
            }
        }
    }
}
