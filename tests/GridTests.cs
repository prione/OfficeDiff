using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string GridBook(string type,int rowAdded,int columnAdded,int width=4,int height=5)
        {
            bool excel=type=="xlsx",word=type=="docx",slides=type=="pptx";
            string name="grid"+rowAdded+columnAdded+width+"x"+height;
            int cols=width+columnAdded,rows=height+rowAdded;
            int split=width>12 ? 11 : 1;
            var data=new StringBuilder();
            for (int r=0;r<rows;r++)
            {
                int i=rowAdded==0 || r<2 ? r : r==2 ? -1 : r-1;
                if (excel) data.Append("<row r='"+(r+1)+"'>");
                if (word || slides) data.Append("<tr h='300000'>");
                for (int c=0;c<cols;c++)
                {
                    int j=columnAdded==0 || c<split ? c : c==split ? -1 : c-1;
                    string value=i<0 ? "R"+c : j<0 ? "C"+i : (rowAdded+columnAdded>0 && i==height-1 && j==width-1) ? "修正" : "v"+i+"-"+j;
                    if (excel)
                    {
                        // Repeating headers and row labels require the rest of the row.
                        if (i==0 || j==0) value="共通";
                        string addr=((char)('A'+c)).ToString()+(r+1);
                        data.Append("<c r='"+addr+"' t='inlineStr'><is><t>"+value+"</t></is></c>");
                    }
                    else if (word || slides)
                        data.Append("<tc><p><r><t>"+value+"</t></r></p></tc>");
                    else
                        data.Append("<Shape ID='"+(1+r*cols+c)+"'><Cell N='PinX' V='"+(1+c)+"'/>"+
                            "<Cell N='PinY' V='"+(9-r)+"'/><Cell N='Width' V='1'/><Cell N='Height' V='1'/>"+
                            "<Text>"+value+"</Text></Shape>");
                }
                if (excel) data.Append("</row>");
                if (word || slides) data.Append("</tr>");
            }
            if (excel) return Worksheet(name,data.ToString(),((char)('A'+cols-1)).ToString()+rows);
            return Create(name+"."+type,z=>{
                if (word)
                    Add(z,"word/document.xml","<document xmlns='w'><body><tbl>"+data+"</tbl></body></document>");
                else if (slides)
                {
                    Add(z,"ppt/presentation.xml","<root"+R+"><sldId id='3' r:id='i'/></root>");
                    Add(z,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/s.xml")+"</Relationships>");
                    Add(z,"ppt/slides/s.xml","<sld><graphicFrame><xfrm><off x='100000' y='100000'/>"+
                        "<ext cx='7200000' cy='4400000'/></xfrm><graphic><tbl>"+data+"</tbl></graphic></graphicFrame></sld>");
                }
                else
                {
                    Add(z,"visio/pages/pages.xml","<Pages"+R+"><Page ID='1'><PageSheet/><Rel r:id='i'/></Page></Pages>");
                    Add(z,"visio/pages/_rels/pages.xml.rels","<Relationships>"+Rel("p.xml")+"</Relationships>");
                    Add(z,"visio/pages/p.xml","<PageContents><Shapes>"+data+"</Shapes></PageContents>");
                }
            });
        }

        static void TestTables()
        {
            foreach (string type in new[]{"xlsx","docx","pptx","vsdx"})
            {
                bool xl=type=="xlsx";
                int w=xl ? 14 : 4,h=xl ? 34 : 5;
                string original=GridBook(type,0,0,w,h);
                foreach (int mode in new[]{1,2,3})
                using (var s=new RenderSession())
                {
                    int rows=mode&1,cols=(mode>>1)&1;
                    var revised=GridBook(type,rows,cols,w,h);
                    s.Start(new[]{original,revised},None).GetAwaiter().GetResult();
                    int expected=(h+rows)*(w+cols)-w*h+1;
                    foreach(bool swap in new[]{false,true})
                    {
                        s.Swapped=swap;
                        var hits=new List<Difference>();
                        var pages=new List<int>();
                        for (int i=1;i<=s.Pages;i++)
                        using (var pair=s.Read(i,true,None).GetAwaiter().GetResult())
                        {
                            var entries=s.Entries(i,pair);
                            var scan=s.ScanEntries(i,true,None).GetAwaiter().GetResult();
                            if (scan.Count!=entries.Count || !scan.Zip(entries,(x,y)=>x.Detail==y.Detail && x.Area==y.Area &&
                                x.Location==y.Location && x.SameTarget(y)).All(x=>x)) throw new Exception("table scan mismatch");
                            hits.AddRange(entries);
                            if (pair.Changed) pages.Add(i);
                        }
                        string label=type+" table "+(rows==1 ? "row ":"")+(cols==1 ? "column ":"")+(swap ? "delete":"add");
                        Check(hits.Count==expected && hits.Count(x=>x.Detail.Contains("修正"))==1 &&
                            hits.Count(x=>x.Detail.Contains(swap ? "削除":"追加"))==expected-1,
                            label+" expected "+expected+" actual "+hits.Count+" "+String.Join(" / ",hits.Take(3).Select(x=>x.Detail)));
                        if (xl)
                        {
                            int n=0;
                            var search=new List<int>();
                            while ((n=FindSheet(s,n))!=0) search.Add(n);
                            Check(search.SequenceEqual(pages),label+" search");
                            if (cols+rows==2) Check(hits.Any(x=>x.Location.Contains(swap ? "O35 → N34":"N34 → O35")),label+" address");
                        }
                    }
                }
            }
        }
    }
}
