using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string RowDocument(string name,int size,int at,int added,int changed,bool formula)
        {
            var xml=new StringBuilder();
            for (int r=1;r<=size+added;r++)
            {
                int id=r<at ? r : r<at+added ? -r : r-added;
                xml.Append("<row r='").Append(r).Append("'><c r='A").Append(r).Append("'><v>")
                    .Append(id==changed ? 555555 : id).Append("</v></c>");
                if (formula && id>0) xml.Append("<c r='M").Append(r).Append("'><f>A").Append(r)
                    .Append("*2</f><v>").Append(id*2).Append("</v></c>");
                xml.Append("</row>");
            }
            return Worksheet(name,xml.ToString(),(formula ? "M":"A")+(size+added));
        }

        static string PageDocument(string name,bool visio,bool revised,bool ids)
        {
            return Create(name+(visio ? ".vsdx":".pptx"),z=>{
                var index=new StringBuilder();
                var links=new StringBuilder("<Relationships>");
                string[] pages=revised ? new[]{"AA","new","BB","CC","DD","edit","FF"} :
                    new[]{"AA","BB","CC","DD","EE","FF"};
                for (int i=0;i<pages.Length;i++)
                {
                    string key=ids && revised && i>0 ? (i==1 ? "99" : i.ToString()) : (i+1).ToString();
                    string rel="r"+i,part=i+".xml";
                    if (visio)
                    {
                        index.Append("<Page ID='"+key+"' Name='図"+i+"'><PageSheet/><Rel r:id='"+rel+"'/></Page>");
                        Add(z,"visio/pages/"+part,"<PageContents><Shapes><Shape ID='1'>"+
                            "<Cell N='PinX' V='2'/><Cell N='PinY' V='2'/><Cell N='Width' V='2'/><Cell N='Height' V='1'/>"+
                            "<Text>"+pages[i]+"</Text></Shape></Shapes></PageContents>");
                        links.Append(Rel(part,rel));
                    }
                    else
                    {
                        index.Append("<sldId id='"+key+"' r:id='"+rel+"'/>");
                        Add(z,"ppt/slides/"+part,"<sld><sp><p><r><t>"+pages[i]+"</t></r></p></sp></sld>");
                        links.Append(Rel("slides/"+part,rel));
                    }
                }
                Add(z,visio ? "visio/pages/pages.xml" : "ppt/presentation.xml","<root"+R+">"+index+"</root>");
                Add(z,visio ? "visio/pages/_rels/pages.xml.rels":"ppt/_rels/presentation.xml.rels",links+"</Relationships>");
            });
        }

        static string Paragraphs(string name,bool revised)
        {
            return Create(name+".docx",z=>{
                var body=new StringBuilder("<document xmlns='w'><body>");
                for (int k=0;k<120;k++)
                {
                    if (revised && k==7) body.Append("<p><r><t>追加した段落</t></r></p>");
                    body.Append("<p><r><t>項目"+(revised && k==93 ? "改訂" : k.ToString())+"</t></r></p>");
                }
                Add(z,"word/document.xml",body+"</body></document>");
            });
        }
        static void CheckPositions(string a,string b,int count,string name)
        {
            using (var s=new RenderSession())
            {
                s.Start(new[]{a,b},None).GetAwaiter().GetResult();
                foreach (bool swap in new[]{false,true})
                {
                    s.Swapped=swap;
                    var hits=new List<Difference>();
                    var pages=new List<int>();
                    for (int i=1;i<=s.Pages;i++)
                    using (var pair=s.Read(i,true,None).GetAwaiter().GetResult())
                    {
                        var rows=s.Entries(i,pair);
                        if (rows.Count!=0) pages.Add(i);
                        hits.AddRange(rows);
                        var scan=s.ScanEntries(i,true,None).GetAwaiter().GetResult();
                        if (scan.Count!=rows.Count || !scan.Zip(rows,(x,y)=>x.SameTarget(y) && x.Detail==y.Detail &&
                            x.Location==y.Location && x.Area==y.Area).All(x=>x)) throw new Exception("scan mismatch "+name);
                    }
                    string label=name+(swap ? " reverse" : " forward");
                    Check(hits.Count==count,label+" expected "+count+", got "+hits.Count+" "+String.Join(" / ",
                        hits.Take(4).Select(h=>h.Location+" "+h.Detail)));
                    if (s.Kind=="Excel")
                    {
                        var found=new List<int>();
                        int n=0;
                        while ((n=FindSheet(s,n))!=0) found.Add(n);
                        Check(found.SequenceEqual(pages),label+" search and jumps");
                        if (name=="Excel boundary")
                            Check(hits.Last().Location.Contains(swap ? "A71 → A70" : "A70 → A71") &&
                                hits.First().Detail.Contains(swap ? "行を削除" : "行を追加"),label+" physical addresses");
                    }
                    else if (s.Kind=="Word") Check(pages.Count==2 && pages[0]==1 && pages[1]>=3,label+" page breaks");
                    else Check(pages.SequenceEqual(new[]{2,6}) && hits[0].Detail.Contains(swap ? "削除":"追加"),label+" original slide/page");
                }
            }
        }

        static void TestInsertions()
        {
            CheckPositions(RowDocument("oldrows",96,32,0,0,true),RowDocument("addrow",96,32,1,70,true),2,"Excel boundary");
            CheckPositions(RowDocument("basepaste",96,5,0,0,false),RowDocument("paste",96,5,70,90,false),71,"Excel paste");
            CheckPositions(Paragraphs("oldpara",false),Paragraphs("insertpara",true),2,"Word paragraph");
            foreach (bool visio in new[]{false,true})
                foreach (bool ids in new[]{false,true})
                {
                    var old=PageDocument("oldpage"+ids,visio,false,ids);
                    var next=PageDocument("addpage"+ids,visio,true,ids);
                    string label=(visio ? "Visio":"PowerPoint")+(ids ? " stable IDs":" renumbered");
                    CheckPositions(old,next,2,label);
                    using (var s=new RenderSession())
                    using (var reopened=new RenderSession())
                    {
                        s.Start(new[]{old,old},None).GetAwaiter().GetResult();
                        using (var pair=s.Read(5,true,None).GetAwaiter().GetResult())
                            Check(reopened.Reopen(new[]{next,old},5,pair.Right,1,None).GetAwaiter().GetResult()==6,
                                label+" save retains original page");
                    }
                }
        }
    }
}
