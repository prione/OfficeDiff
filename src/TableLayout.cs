using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal sealed class SpanCell
        {
            public XElement Element;
            public int Start,Across=1,Down=1;
        }

        internal sealed class RowLayout
        {
            public readonly List<SpanCell> Cells=new List<SpanCell>();
            public int Number,Slot;
            public object Pair;
            public Alignment.Map Columns,Rows;
            public float[] Widths;
            public float Height;
            public bool Nested;
        }

        static int SpanValue(XElement xml,string attr="val",int min=1)
        {
            int n;
            return Int32.TryParse(Attr(xml,attr),out n) ? Math.Max(min,Math.Min(16384,n)) : min;
        }

        // Word omits horizontally covered cells. DrawingML writes a <tc>
        // for each grid position, with hMerge/vMerge on continuations.
        static XElement[] LayoutRows(XElement table,bool word)
        {
            var rows=table.Elements().Where(x=>x.Name.LocalName=="tr").ToArray();
            if (rows.Length==0 || rows[0].Annotation<RowLayout>()!=null) return rows;
            var widths=Child(table,"tblGrid");
            float[] sizes=widths==null ? new float[0] : widths.Elements()
                .Select(c=>Math.Max(1,Number(c,"w",1))).Take(16384).ToArray();
            int width=sizes.Length;
            var vertical=new Dictionary<int,SpanCell>();
            for (int n=0;n<rows.Length;n++)
            {
                var props=Child(rows[n],"trPr");
                var info=new RowLayout { Number=n,Slot=n,Height=Math.Max(23,Number(Child(props,"trHeight"),"val")/20) };
                rows[n].AddAnnotation(info);
                int x=SpanValue(Child(props,"gridBefore"),"val",0);
                var following=new Dictionary<int,SpanCell>();
                foreach (var tc in rows[n].Elements().Where(t=>t.Name.LocalName=="tc"))
                {
                    var pr=Child(tc,"tcPr");
                    int w=word ? SpanValue(Child(pr,"gridSpan")) : SpanValue(tc,"gridSpan");
                    if (x+w>16384) throw new NotSupportedException("表の列数が上限を超えています。");
                    width=Math.Max(width,x+w);
                    var vm=Child(pr,"vMerge");var hm=Child(pr,"hMerge");
                    SpanCell parent;
                    if (!word && (On(tc,"vMerge") || On(tc,"hMerge"))) { x++;continue; }
                    if (word && vm!=null && Attr(vm,"val")!="restart" && vertical.TryGetValue(x,out parent))
                    {
                        parent.Down++;following[x]=parent;x+=w;continue;
                    }
                    if (word && hm!=null && Attr(hm,"val")!="restart" && info.Cells.Count>0)
                    {
                        info.Cells.Last().Across+=w;x+=w;continue;
                    }
                    var c=new SpanCell { Element=tc,Start=x,Across=w,
                        Down=word ? 1 : Math.Min(rows.Length-n,SpanValue(tc,"rowSpan")) };
                    info.Cells.Add(c);
                    if (vm!=null) following[x]=c;
                    if (word)
                    {
                        int children=tc.Elements().Where(t=>t.Name.LocalName=="tbl")
                            .Sum(t=>t.Elements().Count(r=>r.Name.LocalName=="tr"));
                        if (children!=0)
                        {
                            info.Nested=true;
                            info.Height=Math.Max(info.Height,Math.Min(540,23+children*19));
                        }
                    }
                    x+=word ? w : 1;
                }
                vertical=following;
            }
            if (sizes.Length!=width) sizes=Enumerable.Repeat(1f,width).ToArray();
            foreach (var r in rows) r.Annotation<RowLayout>().Widths=sizes;
            return rows;
        }

        static long[][] TableKeys(XElement[] rows,CancellationToken token)
        {
            int width=rows[0].Annotation<RowLayout>().Widths.Length;
            var data=new long[rows.Length][];
            for (int i=0;i<data.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                data[i]=new long[width];
                foreach (var cell in rows[i].Annotation<RowLayout>().Cells)
                    foreach (var t in cell.Element.Descendants().Where(t=>t.Name.LocalName=="t"))
                        data[i][cell.Start]=Alignment.Key(data[i][cell.Start],t.Value);
            }
            return data;
        }

        // Compute one plan per Word table, before any page boundaries are
        // assigned. Retain only its two compact maps in the row metadata.
        static void PairTable(XElement left,XElement right,List<XElement> a,List<XElement> b,CancellationToken token)
        {
            var first=left==null ? new XElement[0] : LayoutRows(left,true);
            var second=right==null ? new XElement[0] : LayoutRows(right,true);
            Alignment rows=null,cols=null;
            if (first.Length>0 && second.Length>0)
            {
                int width=Math.Max(first[0].Annotation<RowLayout>().Widths.Length,second[0].Annotation<RowLayout>().Widths.Length);
                if (width>0 && (long)width*Math.Max(first.Length,second.Length)<=1000000)
                {
                    var x=TableKeys(first,token);var y=TableKeys(second,token);
                    cols=Alignment.Headers(x,y,token);
                    rows=Alignment.Records(x,y,cols,token);
                }
            }
            var pair=new object();
            Action<XElement[],List<XElement>,int,Alignment.Map,Alignment.Map> append=(source,target,k,r,c)=>{
                int i=r==null ? k : r.Source(k);
                XElement line=i>=0 && i<source.Length ? source[i] : null;
                if (line!=null)
                {
                    var info=line.Annotation<RowLayout>();
                    info.Pair=pair;info.Slot=k;info.Rows=r;info.Columns=c;
                }
                target.Add(line);
            };
            int count=rows==null ? Math.Max(first.Length,second.Length) : rows.Length;
            for (int k=0;k<count;k++)
            {
                append(first,a,k,rows==null ? null : rows.Left,cols==null ? null : cols.Left);
                append(second,b,k,rows==null ? null : rows.Right,cols==null ? null : cols.Right);
                if (a.Last()!=null && b.Last()!=null)
                {
                    var l=a.Last().Annotation<RowLayout>();
                    var r=b.Last().Annotation<RowLayout>();
                    // Allow space for nested rows on both sides. Expanding a
                    // child table must not flag the outer row or its siblings.
                    if (l.Nested || r.Nested) l.Height=r.Height=Math.Max(l.Height,r.Height);
                }
            }
        }
    }
}
