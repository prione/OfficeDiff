using System;
using System.Drawing;
using System.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        sealed partial class LegacyLayer
        {
            int ArrayInfo(int id,out int p,out int stride)
            {
                ArraySegment<byte> array;
                p=stride=0;
                if (!arrays.TryGetValue(id,out array) || array.Count<6) return 0;
                p=array.Offset+6;stride=U(p-2);
                if (stride==0xfff0) stride=4;
                return stride>0 ? Math.Min(U(p-6),(array.Count-6)/stride) : 0;
            }

            // OfficeArt pVertices use signed 16/32-bit pairs. 0x80000000+i
            // references a guide rather than a raw coordinate.
            double[] Guides()
            {
                int p,stride;
                int count=ArrayInfo(0x156,out p,out stride);
                if (stride!=8) return new double[0];
                var table=new double[count];
                for (int i=0;i<count;i++,p+=8)
                {
                    int op=U(p);
                    Func<int,double> arg=k=>{
                        int v=U(p+2*k);
                        if ((op&(1<<(12+k)))==0) return (short)v;
                        if (v>=0x400 && v<0x400+i) return table[v-0x400];
                        if (v>=0x147 && v<=0x150) return Value(v);
                        if (v>=0x140 && v<=0x143) return Value(v,v<0x142 ? 0 : 21600);
                        return 0;
                    };
                    double x=arg(1),y=arg(2),z=arg(3);
                    double r=0;
                    const double rad=Math.PI/(180*65536);
                    switch(op&0x1fff)
                    {
                        case 0:r=x+y-z;break;
                        case 1:r=z==0 ? 0 : x*y/z;break;
                        case 2:r=(x+y)/2;break;
                        case 3:r=Math.Abs(x);break;
                        case 4:r=Math.Min(x,y);break;
                        case 5:r=Math.Max(x,y);break;
                        case 6:r=x>0 ? y : z;break;
                        case 7:r=Math.Sqrt(x*x+y*y+z*z);break;
                        case 8:r=Math.Atan2(y,x)/rad;break;
                        case 9:r=x*Math.Sin(y*rad);break;
                        case 10:r=x*Math.Cos(y*rad);break;
                        case 11:r=x*Math.Cos(Math.Atan2(z,y));break;
                        case 12:r=x*Math.Sin(Math.Atan2(z,y));break;
                        case 13:r=Math.Sqrt(Math.Max(0,x));break;
                        case 14:r=x+(y-z)*65536;break;
                        case 15:r=y==0 ? 0 : z*Math.Sqrt(Math.Max(0,1-x*x/(y*y)));break;
                        case 16:r=x*Math.Tan(y*rad);break;
                    }
                    if (Math.Abs(r)<1e10) table[i]=r;
                }
                return table;
            }

            void Freeform(FlowNode n)
            {
                int p,stride;
                int count=ArrayInfo(0x145,out p,out stride);
                if (count<2 || (stride!=4 && stride!=8)) return;
                var guides=Guides();
                Func<int,double> coord=i=>{
                    if (stride==4) return BitConverter.ToInt16(data,i);
                    int v=I(i);
                    return v<Int32.MinValue+guides.Length ? guides[v&0x7fffffff] : v;
                };
                int x=Value(0x140),y=Value(0x141);
                double w=Value(0x142,21600)-(double)x,h=Value(0x143,21600)-(double)y;
                var points=new PointF[count];
                var angles=new bool[count];
                for (int j=0;j<count;j++,p+=stride)
                {
                    var pt=points[j]=new PointF((float)coord(p),(float)coord(p+stride/2));
                    // Converted DrawingML arcs can be stored as two pairs:
                    // literal radii followed by references to two angle guides.
                    angles[j]=w==0 && h==0 && stride==8 && j>0 && I(p)<Int32.MinValue+guides.Length &&
                        I(p+4)<Int32.MinValue+guides.Length && Math.Abs(pt.X)<=360 && Math.Abs(pt.Y)<=360 &&
                        pt.Y!=0 && points[j-1].X>0 && points[j-1].Y>0;
                }
                int num=ArrayInfo(0x146,out p,out stride),next=0;
                var path=new PathBuilder();
                if (num>0 && stride==2)
                {
                    for (int j=0;j<num;j++,p+=2)
                    {
                        int seg=U(p),op=seg>>13,len=seg&8191;
                        if (op==2 && next<count) path.Move(points[next++]);
                        else if (op==0)
                        {
                            for (int k=0;k<Math.Max(1,len) && next<count;k++,next++)
                            {
                                if (next+1<count && angles[next+1])
                                {
                                    var radii=points[next++];
                                    path.Arc(radii.X,radii.Y,points[next].X*Math.PI/180,points[next].Y*Math.PI/180);
                                }
                                else path.Add(points[next]);
                            }
                        }
                        else if (op==1)
                        {
                            for (int k=0;k<Math.Max(1,len) && next+2<count;k++,next+=3)
                                path.Curve(points[next],points[next+1],points[next+2]);
                        }
                        else if (op==3) path.Close();
                        else if (op==4) path.End();
                        else if (op==5)
                        {
                            int code=(seg>>8)&31;
                            if (code==10) path.Current.Fill="none";
                            else if (code==11) path.Current.Stroke=false;
                            else if (code==9 && next+1<count)
                            {
                                path.Curve(points[next],points[next+1],points[next+1],true);next+=2;
                            }
                            else if (code>=1 && code<=8)
                            {
                                for (int k=0;k<(seg&255) && next<count;k++) path.Add(points[next++]);
                            }
                        }
                    }
                }
                else
                {
                    int kind=Value(0x144,1);
                    path.Move(points[next++]);
                    if (kind==2 || kind==3)
                        for (;next+2<count;next+=3) path.Curve(points[next],points[next+1],points[next+2]);
                    while (next<count) path.Add(points[next++]);
                    if (kind==1 || kind==3) path.Close();
                }
                path.End();
                foreach (var contour in path.Paths)
                {
                    // A zero geometry size denotes path-local units in some
                    // exports. Each layer can use an independent coordinate grid.
                    var all=contour.Figures.SelectMany(line=>line);
                    double width=w==0 ? Math.Max(1,all.Max(q=>q.X)-x) : w;
                    double height=h==0 ? Math.Max(1,all.Max(q=>q.Y)-y) : h;
                    // Parallel dividers on a predefined process are inset
                    // equally. Their endpoints omit the path's outer boundary.
                    var parts=contour.Figures;
                    if (w==0 && x==0 && contour.Fill=="none" && parts.Count==2 &&
                        parts.All(f=>f.Length==2 && f[0].X==f[1].X && f[0].X>0) &&
                        parts[0][0].X!=parts[1][0].X)
                        width=parts[0][0].X+parts[1][0].X;
                    foreach (var line in contour.Figures)
                        for (int i=0;i<line.Length;i++)
                            line[i]=new PointF((float)((line[i].X-x)*n.W/width),(float)((line[i].Y-y)*n.H/height));
                }
                path.Apply(n);
                if (n.Paths!=null) n.Kind="custom";
            }
        }
    }
}
