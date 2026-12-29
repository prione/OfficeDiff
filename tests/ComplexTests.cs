using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string ComplexWord(string xml)
        {
            return Create(Guid.NewGuid()+".docx",z=>Add(z,"word/document.xml",
                "<document xmlns='w'><body>"+xml+"</body></document>"));
        }
        static string Para(string value)
        {
            return "<p><r><t>"+value+"</t></r></p>";
        }

        static List<Difference> Visible(RenderSession s,bool swap,bool ignore=true)
        {
            var hits=new List<Difference>();
            var pages=new List<int>();
            s.Swapped=swap;
            for(int i=1;i<=s.Pages;i++)
            using (var pair=s.Read(i,ignore,None).GetAwaiter().GetResult())
            {
                var items=s.Entries(i,pair);
                var scan=s.ScanEntries(i,ignore,None).GetAwaiter().GetResult();
                if (items.Count!=scan.Count || pair.Changed!=(items.Count>0) ||
                    !items.Zip(scan,(a,b)=>a.SameTarget(b) && a.Location==b.Location &&
                        a.Area==b.Area && a.Detail==b.Detail).All(ok=>ok)) throw new Exception("search differs from view");
                if (items.Count>0) pages.Add(i);
                hits.AddRange(items);
            }
            if (s.Kind=="Excel")
            {
                int page=0;
                var found=new List<int>();
                while ((page=FindSheet(s,page))!=0) found.Add(page);
                if (!found.SequenceEqual(pages)) throw new Exception("Excel search skipped a structural change");
            }
            return hits;
        }

        static void BothDirections(string name,string left,string right,int count,Func<List<Difference>,bool> valid)
        {
            using (var s=new RenderSession())
            {
                s.Start(new[]{left,right},None).GetAwaiter().GetResult();
                foreach(bool swap in new[]{false,true})
                {
                    var hits=Visible(s,swap);
                    Check(hits.Count==count && valid(hits),name+(swap?" reversed":" forward")+" ("+hits.Count+") "+
                        String.Join(" | ",hits.Take(4).Select(d=>d.Location+" "+d.Detail)));
                }
            }
        }

        static string GridFile(string type,string[][] rows,string merge="",bool inner=false)
        {
            var data=new StringBuilder();
            for(int i=0;i<rows.Length;i++)
            {
                if (type=="xlsx") data.Append("<row r='"+(i+1)+"'>");
                else if (type!="vsdx") data.Append("<tr h='250000'>");
                for (int j=0;j<rows[i].Length;j++)
                {
                    string v=rows[i][j];
                    if (type=="xlsx")
                        data.Append("<c r='"+(char)('A'+j)+(i+1)+"' t='inlineStr'><is><t>"+v+"</t></is></c>");
                    else if (type=="vsdx")
                        data.Append("<Shape ID='"+(1+i*rows[i].Length+j)+"'><Cell N='PinX' V='"+(1+j)+"'/>"+
                            "<Cell N='PinY' V='"+(9-i)+"'/><Cell N='Width' V='1'/><Cell N='Height' V='1'/><Text>"+v+"</Text></Shape>");
                    else if (i==0 && merge!="" && j<2)
                    {
                        if (type=="docx")
                        {
                            if (j==0) data.Append("<tc><tcPr><gridSpan val='2'/></tcPr>"+Para(v)+"</tc>");
                        }
                        else data.Append(j==0 ? "<tc gridSpan='2'>"+Para(v)+"</tc>" : "<tc hMerge='1'/>");
                    }
                    else data.Append("<tc>"+Para(v)+"</tc>");
                }
                if (type!="vsdx") data.Append(type=="xlsx" ? "</row>" : "</tr>");
            }
            string xml="<tbl>"+data+"</tbl>";
            if (inner) xml="<tbl><tr><tc>"+Para("内訳")+xml+"</tc><tc>"+Para("固定")+"</tc></tr></tbl>";
            if (type=="docx") return ComplexWord(xml);
            return Create(Guid.NewGuid()+"."+type,z=>{
                if (type=="xlsx")
                {
                    Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='表' r:id='i'/></sheets></workbook>");
                    Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/a.xml")+"</Relationships>");
                    Add(z,"xl/worksheets/a.xml","<worksheet><dimension ref='A1:"+(char)('A'+rows[0].Length-1)+rows.Length+
                        "'/><sheetData>"+data+"</sheetData>"+(merge=="" ? "" : "<mergeCells><mergeCell ref='"+merge+"'/></mergeCells>")+"</worksheet>");
                }
                else if (type=="pptx")
                {
                    Add(z,"ppt/presentation.xml","<root"+R+"><sldId id='3' r:id='i'/></root>");
                    Add(z,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/s.xml")+"</Relationships>");
                    Add(z,"ppt/slides/s.xml","<sld><graphicFrame><xfrm><off x='150000' y='150000'/>"+
                        "<ext cx='7200000' cy='4400000'/></xfrm><graphic>"+xml+"</graphic></graphicFrame></sld>");
                }
                else
                {
                    Add(z,"visio/pages/pages.xml","<Pages"+R+"><Page ID='1'><PageSheet/><Rel r:id='i'/></Page></Pages>");
                    Add(z,"visio/pages/_rels/pages.xml.rels","<Relationships>"+Rel("p.xml")+"</Relationships>");
                    Add(z,"visio/pages/p.xml","<PageContents><Shapes>"+data+"</Shapes></PageContents>");
                }
            });
        }

        static void TestComplex()
        {
            // Check the edit trace against a small independent LCS oracle.
            var random=new Random(46);
            for(int trial=0;trial<500;trial++)
            {
                int m=random.Next(24),n=random.Next(24);
                var a=Enumerable.Range(0,m).Select(i=>(long)random.Next(5)).ToArray();
                var b=Enumerable.Range(0,n).Select(i=>(long)random.Next(5)).ToArray();
                var lengths=new int[m+1,n+1];
                for(int i=0;i<m;i++)
                    for(int j=0;j<n;j++)
                        lengths[i+1,j+1]=a[i]==b[j] ? lengths[i,j]+1 : Math.Max(lengths[i+1,j],lengths[i,j+1]);
                int last=m,next=n,hits=0;
                if (!Alignment.Myers(m,n,(i,j)=>a[i]==b[j],(i,j)=>{
                    if (i>=last || j>=next || a[i]!=b[j]) throw new Exception("invalid path");
                    last=i;next=j;hits++;
                },None) || lengths[m,n]!=hits) throw new Exception("edit path length");
                var plan=Alignment.Join(a,b,None,true);
                for (int i=0;i<m;i++)
                    if (plan.Left.Source(plan.Left.Position(i))!=i) throw new Exception("lost left source");
                for (int j=0;j<n;j++)
                    if (plan.Right.Source(plan.Right.Position(j))!=j) throw new Exception("lost right source");
                for (int k=0;k<plan.Length;k++)
                    if (plan.Left.Source(k)<0 && plan.Right.Source(k)<0) throw new Exception("empty pair");
            }
            Check(true,"500 repeated-sequence traces and mapping round trips");
            string middle=String.Concat(Enumerable.Range(0,365).Select(i=>"繰り返し文章"+i+"。"));
            BothDirections("two edits inside one long paragraph",ComplexWord(Para("案。"+middle+"甲です。")),
                ComplexWord(Para("変更履歴。"+middle+"乙です。")),2,h=>h[0].Page==1 && h[1].Page>1 &&
                    h[0].Matches("変更履歴") && h[1].Matches("乙"));
            BothDirections("split paragraph plus edit",ComplexWord(Para("受付完了後に審査を申請します。")),
                ComplexWord(Para("受付完了後に")+Para("審査を依頼します。")),1,h=>h[0].Matches("依頼"));
            BothDirections("split without content change",ComplexWord(Para("受付完了後に審査を申請します。")),
                ComplexWord(Para("受付完了後に")+Para("審査を申請します。")),0,h=>true);
            var old=new[]{"第1章","確認","第2章","確認","第3章","確認","第4章"};
            var revised=new[]{"第1章","第2章","確認","第3章","確認","追記","第4章"};
            BothDirections("same count with repeated text",ComplexWord(String.Concat(old.Select(Para))),
                ComplexWord(String.Concat(revised.Select(Para))),2,h=>h[0].Matches("確認") && h[1].Matches("追記"));
            BothDirections("ambiguous identical lines count",ComplexWord(String.Concat(Enumerable.Repeat(Para("確認"),22))),
                ComplexWord(String.Concat(Enumerable.Repeat(Para("確認"),21))),1,h=>h[0].Matches("確認"));
            BothDirections("long whitespace only",ComplexWord(Para("長文"+middle)),ComplexWord(Para("長　 文"+middle+"　")),0,h=>true);
            var standard=Enumerable.Range(0,6).Select(i=>i==0 ? new[]{"番号","状態","氏名","備考"} :
                new[]{"ID"+i,"確認","係"+i,"なし"}).ToArray();
            var moved=standard.Select(r=>new[]{r[0],r[2],r[3],r[1]}).ToList();
            var row=moved[2];moved.RemoveAt(2);moved.Insert(4,row);row[3]="保留";
            foreach(var ext in new[]{"docx","pptx","xlsx","vsdx"})
            {
                BothDirections(ext+" row and column move plus edit",GridFile(ext,standard),GridFile(ext,moved.ToArray()),3,
                    h=>h.Count(t=>t.Matches("表の構造"))==2 && h.Any(t=>t.Matches("行を移動")) &&
                        h.Any(t=>t.Matches("列を移動")) && h.Any(t=>!t.Structure && t.Matches("保留")));
            }
            foreach(var ext in new[]{"docx","pptx","xlsx"})
            {
                var added=standard.ToList();added.Insert(3,new[]{"ID新","確認","別担当","なし"});
                BothDirections(ext+" merged heading plus insert",GridFile(ext,standard,"A1:B1"),GridFile(ext,added.ToArray(),"A1:B1"),
                    4,h=>h.All(t=>t.Matches("追加") || t.Matches("削除")));
            }
            BothDirections("Excel merge alone",GridFile("xlsx",standard,"A1:B1"),GridFile("xlsx",standard,"A1:C1"),1,
                h=>h[0].Matches("セル結合") && h[0].Matches("表の構造") && !h[0].Matches("罫線・背景"));
            var nested=standard.ToList();nested.Insert(2,new[]{"新規","確認","新担当","なし"});
            BothDirections("nested table",GridFile("docx",standard,"",true),GridFile("docx",nested.ToArray(),"",true),
                4,h=>h.All(t=>t.Matches("追加") || t.Matches("削除")));
            var multi=Enumerable.Range(1,75).Select(k=>new[]{"共通","ID"+k,"確認"}).ToList();
            var original=GridFile("docx",multi.ToArray());
            multi.Insert(28,new[]{"共通","新規","確認"});
            multi[62][2]="保留";
            BothDirections("Word table across three pages",original,GridFile("docx",multi.ToArray()),4,h=>h.Last().Page>=3 && h.Last().Matches("保留"));
            var vm="<tc><tcPr><vMerge val='restart'/></tcPr>"+Para("結合")+"</tc>";
            var body="<tbl><tr>"+vm+"<tc>"+Para("固定")+"</tc></tr><tr><tc><tcPr><vMerge/></tcPr></tc><tc>"+Para("甲")+"</tc></tr></tbl>";
            BothDirections("vertical merge plus adjacent change",ComplexWord(body),ComplexWord(body.Replace("甲","乙")),1,h=>h[0].Matches("乙"));
        }
    }
}
