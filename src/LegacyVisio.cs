using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // VSD v6/v11. Only expand the trailer and the page directory at open.
        // Page chunks, including their embedded bitmaps, are decoded on demand.
        sealed class VisioStream
        {
            public int Kind, Offset, Size, Flags;
            public VisioStream(byte[] b,int i)
            {
                Kind=BitConverter.ToInt32(b,i);
                Offset=BitConverter.ToInt32(b,i+8);
                Size=BitConverter.ToInt32(b,i+12);
                Flags=BitConverter.ToUInt16(b,i+16);
            }
            bool Packed { get { return (Flags&2)!=0; } }

            public byte[] Expand(byte[] doc, System.Threading.CancellationToken token)
            {
                if (Offset<0 || Size<0 || Size>doc.Length-Offset) throw new InvalidDataException("図面の参照範囲が不正です。");
                if (!Packed)
                {
                    var copy=new byte[Size];
                    Buffer.BlockCopy(doc,Offset,copy,0,Size);
                    return copy;
                }
                // LZSS with a 4 KiB circular dictionary, 18-byte lookahead.
                var window = new byte[4096];
                int cursor=4096-18;
                using (var output = new MemoryStream())
                {
                    int i=Offset, end=Offset+Size;
                    while (i<end)
                    {
                        if (output.Length>MaxPart) throw new InvalidDataException("図面の展開サイズが大きすぎます。");
                        token.ThrowIfCancellationRequested();
                        int bits=doc[i++];
                        for (int bit=1;bit<=128 && i<end;bit*=2)
                        {
                            int count=1, match=0;
                            bool literal=(bits&bit)!=0;
                            if (!literal)
                            {
                                if (i+1>=end) { i=end; break; }
                                int pair=BitConverter.ToUInt16(doc,i);
                                i+=2;
                                count=3+((pair>>8)&15);
                                match=(pair&255)|((pair>>4)&3840);
                            }
                            for (int j=0;j<count;j++)
                            {
                                byte v=literal ? doc[i++] : window[(match+j)&4095];
                                output.WriteByte(v);
                                window[cursor++&4095]=v;
                            }
                        }
                    }
                    return output.ToArray();
                }
            }

            public IEnumerable<VisioStream> Children(byte[] doc)
            {
                var data=Expand(doc,System.Threading.CancellationToken.None);
                int shift=Packed ? 4 : 0;
                int p=checked(BitConverter.ToInt32(data,shift)+shift);
                int count=BitConverter.ToInt32(data,p);
                if (count<0 || count>100000 || count>(data.Length-p-8)/18) throw new InvalidDataException("図面の索引が不正です。");
                for (int i=0; i<count; i++) yield return new VisioStream(data,p+8+18*i);
            }
        }

        void ReadBinaryVisio(Stream input)
        {
            if (input.Length>MaxPart || input.Length<54) throw new NotSupportedException("Visio 文書のサイズが対応範囲外です。");
            var data=new byte[(int)input.Length];
            int count=0;
            while (count<data.Length)
            {
                int read=input.Read(data,count,data.Length-count);
                if (read==0) throw new EndOfStreamException();
                count+=read;
            }
            int version=data[26];
            if (version!=11 && version!=6) throw new NotSupportedException("Visio の旧形式は VSD 6 と 11 に対応しています。");
            foreach (var directory in new VisioStream(data,36).Children(data))
            {
                if (directory.Kind!=0x27) continue;
                foreach (var page in directory.Children(data))
                {
                    if (page.Kind!=0x15) continue;
                    if ((page.Flags>>4)<8) throw new NotSupportedException("未対応の Visio ページ構造です。");
                    pageContent.Add(()=>DrawVsdPage(null,page.Expand(data,stop),version));
                    views.Add(frame => DrawVsdPage(frame,page.Expand(data,stop),version));
                }
            }
        }

        // Trailer size depends on list membership, hierarchy and VSD version.
        static int VsdTrailer(int v,int type,int list,int level,int flag)
        {
            if (type==31 || type==201) return 0;
            if (v==6)
                return list!=0 || (type>=100 && type<=115) || type==118 || type==44 || type==13 ? 8 : 0;
            if (type==45 || type==209) return 0;
            bool order=list!=0 || type==44 || type==101 || type==102 || (type>=105 && type<=107) || type==112 || type==113;
            bool suffix=list!=0 || (level==2 && (flag==85 || (flag==84 && type==170))) ||
                (level==3 && flag!=80 && flag!=84);
            switch (type)
            {
                case 100: case 101: case 102: case 105: case 106: case 107: case 111:
                case 113: case 146: case 169: case 180: case 182: case 185: case 199: suffix=true; break;
            }
            return (order?8:0)+(suffix?4:0);
        }

        static float VsdValue(byte[] data,int offset)
        {
            double value=BitConverter.ToDouble(data,offset);
            return Math.Abs(value)<100000 ? (float)value : 0;
        }

        static Color VsdColor(byte[] data,int offset)
        {
            return Color.FromArgb(data[offset],data[offset+1],data[offset+2]);
        }

        static byte[] VsdPicture(byte[] data,int offset,int size)
        {
            if (size>32*1024*1024) throw new InvalidDataException("画像が大きすぎます。");
            bool dib=size>=40 && BitConverter.ToInt32(data,offset)==40;
            var result=new byte[size+(dib?14:0)];
            if (dib)
            {
                int bits=BitConverter.ToUInt16(data,offset+14);
                int palette=BitConverter.ToInt32(data,offset+32);
                if (palette==0 && bits<=8) palette=1<<bits;
                int extra=BitConverter.ToInt32(data,offset+16)==3 ? 12 : 0;
                int start=checked(54+4*palette+extra);
                if (start<54 || start>=result.Length) throw new InvalidDataException("図面の画像が不正です。");
                result[0]=66; result[1]=77;
                BitConverter.GetBytes(result.Length).CopyTo(result,2);
                BitConverter.GetBytes(start).CopyTo(result,10);
            }
            Buffer.BlockCopy(data,offset,result,dib?14:0,size);
            return result;
        }

        long DrawVsdPage(PageFrame frame,byte[] data,int version)
        {
            var shapes=new List<DiagramShape>();
            DiagramShape shape=null;
            float width=8.5f,height=11;
            int pos=0;
            while (pos<=data.Length-19)
            {
                if (data[pos]==0) { pos++; continue; }
                stop.ThrowIfCancellationRequested();
                int type=BitConverter.ToInt32(data,pos);
                int length=BitConverter.ToInt32(data,pos+12);
                int trail=VsdTrailer(version,type,BitConverter.ToInt32(data,pos+8),
                    BitConverter.ToUInt16(data,pos+16),data[pos+18]);
                int p=pos+19;
                if (length<0 || length>data.Length-p) throw new InvalidDataException("図面のデータが不正です。");
                pos=checked(p+length+trail);
                if (type==0x92 && length>=18)
                {
                    width=VsdValue(data,p+1);
                    height=VsdValue(data,p+10);
                }
                if (type==0x47 || type==0x48 || type==0x4e)
                {
                    shape = new DiagramShape { Id=BitConverter.ToUInt32(data,p-15).ToString(), Group=type==0x47 };
                    shapes.Add(shape);
                }
                if (shape==null) continue;
                if (type==0x9b && length>=63)
                {
                    shape.X=VsdValue(data,p+1); shape.Y=VsdValue(data,p+10);
                    shape.W=VsdValue(data,p+19); shape.H=VsdValue(data,p+28);
                    shape.LocalX=VsdValue(data,p+37); shape.LocalY=VsdValue(data,p+46);
                    shape.Angle=VsdValue(data,p+55);
                }
                else if (type==0x0e && length>8)
                    shape.Caption=(version==11 ? Encoding.Unicode : Encoding.Default).GetString(data,p+8,length-8);
                else if (type==0x94 && length>=26)
                {
                    shape.Ink=VsdColor(data,p+7);
                    shape.Bold=(data[p+11]&1)!=0;
                    shape.Size=72*VsdValue(data,p+18);
                }
                else if (type==0x0c && length>0) shape.Bitmap=VsdPicture(data,p,length);
                else if (type==0x8f) shape.Ellipse=true;
                else if ((type==0x8a || type==0x8b || type==0x8c) && length>=18)
                    shape.Points.Add(new PointF(VsdValue(data,p+1),VsdValue(data,p+10)));
                else if (type==0x85 && length>=15)
                    shape.Stroke=data[p+14]==0 ? Color.Transparent : VsdColor(data,p+10);
                else if (type==0x86 && length>=11)
                    shape.Fill=data[p+10]==0 ? Color.Transparent : VsdColor(data,p+1);
            }
            if (frame!=null) { DrawDiagram(frame,width,height,shapes);return 0; }
            long key=0;
            foreach (var s in shapes) key=Alignment.Key(key,s.Caption);
            return key;
        }
    }
}
