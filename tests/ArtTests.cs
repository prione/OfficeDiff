using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    static partial class Tests
    {
        static void TestArt()
        {
            using (var stream=Program.Resource("art.xls.zip"))
            using (var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            {
                // These BIFF8 files have Japanese TxO text, FONT/PALETTE,
                // freeform OfficeArt vertices and four connector solver rules.
                var files=new string[5];
                for (int i=0;i<files.Length;i++)
                {
                    files[i]=Path.Combine(dir,"svn-temp-"+i);
                    using (var input=zip.GetEntry("test"+i+".xls").Open())
                    using (var output=File.Create(files[i])) input.CopyTo(output);
                }
                using (var pkg=Package.Direct(files[0],None))
                {
                    var items=pkg.Tiles.First().Drawings;
                    Check(items.Count==9 && items.Count(d=>d.Shape.Connector)==4,"BIFF OfficeArt shapes, connectors and no duplicate preview");
                    var start=items.Single(d=>d.Shape.Text=="経費申請").Shape;
                    var terminal=start.Paths.Single().Figures.Single();
                    Check(terminal.Length>90 && terminal.Min(p=>p.X)<.1 && terminal.Max(p=>p.Y)>start.H-.1,
                        "BIFF arc guide pairs on a rounded terminal");
                    var process=items.Single(d=>d.Shape.Text=="支払登録").Shape;
                    Check(process.Paths.Count==3 && process.Paths.All(path=>path.Figures.First().Max(p=>p.Y)>process.H-.1),
                        "BIFF multi-path outlines share the same drawing extent");
                    var dividers=process.Paths[1].Figures;
                    Check(dividers.Count==2 && dividers[0][0].X>0 && dividers[1][0].X<process.W,
                        "BIFF inset dividers stay inside the outline");
                    var decision=items.Single(d=>d.Shape.Text=="金額確認").Shape;
                    Check(decision.Paths.Single().Figures.Single().Length==5 && decision.Fill.R==255 && decision.Fill.G==244,
                        "BIFF freeform diamond, font runs and fill");
                }
                for (int i=0;i<files.Length;i++)
                using (var session=new RenderSession())
                {
                    session.Start(new[]{files[0],files[i]},None).GetAwaiter().GetResult();
                    Check(FindSheet(session,0)==(i==0 ? 0 : 1),"BIFF pre-render search "+i);
                    using (var pair=session.Read(1,true,None).GetAwaiter().GetResult())
                    {
                        var list=session.Entries(1,pair);
                        if (i==0) Check(list.Count==0,"BIFF identical diagrams");
                        if (i==1) Check(list.Any(e=>e.Matches("支払登録 → 振込登録")) && list.Any(e=>e.Matches("塗りつぶし")),
                            "BIFF fill and text change");
                        if (i==2)
                        {
                            var row=list.Single();
                            Check(row.Type==4 && row.Matches("上長承認 → 経理承認") && pair.Before.Wires.Count==1 &&
                                pair.After.Wires.Count==1,"BIFF connector-only edit with before/after traces");
                        }
                        if (i==3) Check(list.Single().Matches("経費申請 → 経費承認"),"BIFF textbox edit");
                        if (i==4) Check(list.Single().Type==1,"BIFF font color alone");
                    }
                }
            }
            TestSmart();
            TestCustom();
        }

        const string Model="<dataModel><ptLst><pt type='doc' modelId='root'><prSet loTypeId='tree'/></pt>"+
            "<pt modelId='a'><t><p><r><t>管理</t></r></p></t></pt><pt modelId='b'><t><p><r><t>総務</t></r></p></t></pt>"+
            "<pt modelId='c'><t><p><r><rPr><solidFill><srgbClr val='115599'/></solidFill></rPr><t>受付</t></r></p></t></pt>"+
            "<pt type='pres' modelId='P'/></ptLst><cxnLst><cxn srcId='root' destId='a'/>"+
            "<cxn srcId='root' destId='b' srcOrd='1'/><cxn srcId='a' destId='c'/>"+
            "<cxn type='presOf' srcId='c' destId='P'/></cxnLst><extLst><dataModelExt relId='view'/></extLst></dataModel>";

        static string DiagramBook(string model,bool cache,bool slide=false,string layout=null)
        {
            return Create(Guid.NewGuid()+(slide ? ".pptx" : ".xlsx"),z=>{
                string part=slide ? "ppt/slides/slide1.xml" : "xl/drawings/drawing1.xml";
                string folder=slide ? "ppt/diagrams/" : "xl/diagrams/";
                string frame="<graphicFrame><nvGraphicFramePr><cNvPr id='3'/></nvGraphicFramePr>"+
                    "<xfrm><off x='127000' y='127000'/><ext cx='5080000' cy='2540000'/></xfrm>"+
                    "<graphic><graphicData><relIds dm='model' lo='layout'/></graphicData></graphic></graphicFrame>";
                if (slide)
                {
                    Add(z,"ppt/presentation.xml","<presentation"+R+"><sldId r:id='i'/></presentation>");
                    Add(z,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/slide1.xml")+"</Relationships>");
                    Add(z,part,"<sld><spTree>"+frame+"</spTree></sld>");
                }
                else
                {
                    Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='組織' r:id='i'/></sheets></workbook>");
                    Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                    Add(z,"xl/worksheets/s.xml","<worksheet><dimension ref='A1:L64'/><sheetData/></worksheet>");
                    Add(z,"xl/worksheets/_rels/s.xml.rels","<Relationships>"+Rel("../drawings/drawing1.xml")+"</Relationships>");
                    Add(z,part,"<wsDr>"+At(30,660,400,200,frame)+"</wsDr>");
                }
                Add(z,part.Replace("/"+Path.GetFileName(part),"/_rels/"+Path.GetFileName(part)+".rels"),
                    "<Relationships>"+Rel("../diagrams/data1.xml","model")+
                    (layout!=null ? Rel("../diagrams/layout1.xml","layout") : "")+
                    (cache ? Rel("../diagrams/drawing1.xml","view") : "")+"</Relationships>");
                Add(z,folder+"data1.xml",model);
                if (layout!=null) Add(z,folder+"layout1.xml",layout);
                if (!cache) return;
                string shapes="";
                foreach (var id in new[]{"a","b","P"})
                    shapes+="<sp modelId='"+id+"'><nvSpPr><cNvPr id='0'/></nvSpPr><spPr><xfrm><off x='"+
                        (id=="a" ? 0 : id=="b" ? 2000000 : 700000)+"' y='"+(id=="P" ? 1250000 : 0)+
                        "'/><ext cx='1400000' cy='900000'/></xfrm><prstGeom prst='ellipse'/></spPr>"+
                        "<txBody><p><r><t>古いキャッシュ</t></r></p></txBody></sp>";
                Add(z,folder+"drawing1.xml","<drawing><spTree>"+shapes+"</spTree></drawing>");
            });
        }
        static string SmartDocument(string model)
        {
            return Create(Guid.NewGuid()+".docx",z=>{
                Add(z,"word/document.xml","<document><body><p><r><drawing><inline><extent cx='5080000' cy='2540000'/>"+
                    "<graphic><graphicData><relIds dm='a'/></graphicData></graphic></inline></drawing></r></p></body></document>");
                Add(z,"word/_rels/document.xml.rels","<Relationships>"+Rel("diagrams/data1.xml","a")+"</Relationships>");
                Add(z,"word/diagrams/data1.xml",model);
            });
        }

        static void TestSmart()
        {
            foreach (bool cache in new[]{false,true})
            {
                var original=DiagramBook(Model,cache);
                string[] values={ Model,Model.Replace("受付","受　付"),Model.Replace("受付","完了"),
                    Model.Replace("srcId='a' destId='c'","srcId='b' destId='c'"),Model.Replace("115599","445566"),
                    Model.Replace("loTypeId='tree'","loTypeId='list'"),Model.Replace("'c'","'otherId'") };
                for (int i=0;i<values.Length;i++)
                using (var s=new RenderSession())
                {
                    s.Start(new[]{original,DiagramBook(values[i],cache)},None).GetAwaiter().GetResult();
                    bool change=i>=2 && i!=6;
                    Check(FindSheet(s,0)==(change ? 2 : 0),"SmartArt search, cached="+cache+" case "+i);
                    using (var pair=s.Read(2,true,None).GetAwaiter().GetResult())
                    {
                        Check(pair.Changed==change,"SmartArt rendering agrees with search "+i);
                        var list=s.Entries(2,pair);
                        if (i==1) { pair.Compare(false);Check(pair.Changed,"strict SmartArt text"); }
                        if (i==2) Check(list.Single().Matches("受付 → 完了") && list[0].Matches("組織") && list[0].Page==2,
                            "SmartArt model text wins over stale cache");
                        if (i==3) Check(list.Single().Type==4 && list[0].Matches("管理 → 総務"),"SmartArt hierarchy without pixel changes");
                        if (i==4) Check(list.Single().Type==1,"SmartArt font color");
                        if (i==5) Check(list.Single().Matches("レイアウト"),"SmartArt layout changed");
                    }
                }
            }
            AssertDirect(SmartDocument(Model),SmartDocument(Model.Replace("受付","完了")),"T");
            AssertDirect(DiagramBook(Model,true,true),DiagramBook(Model.Replace("受付","完了"),true,true),"T");
        }

        const string PathShape="<sp><nvSpPr><cNvPr id='7' name='独自図形'/></nvSpPr><spPr><custGeom>"+
            "<avLst><gd name='adj' fmla='val 25000'/></avLst><gdLst><gd name='x' fmla='*/ w adj 100000'/>"+
            "<gd name='y' fmla='+- h 0 hd2'/></gdLst><cxnLst><cxn ang='0'><pos x='x' y='y'/></cxn></cxnLst>"+
            "<rect l='x' t='t' r='r' b='b'/><pathLst><path stroke='0'><moveTo><pt x='x' y='t'/></moveTo>"+
            "<lnTo><pt x='hc' y='t'/></lnTo><arcTo wR='wd2' hR='hd2' stAng='3cd4' swAng='cd2'/>"+
            "<quadBezTo><pt x='l' y='b'/><pt x='x' y='y'/></quadBezTo><close/></path>"+
            "<path fill='none'><moveTo><pt x='l' y='t'/></moveTo><cubicBezTo><pt x='wd4' y='vc'/>"+
            "<pt x='hc' y='vc'/><pt x='r' y='b'/></cubicBezTo></path></pathLst></custGeom>"+
            "<solidFill><srgbClr val='335599'/></solidFill></spPr></sp>";

        static void TestCustom()
        {
            string a=At(40,642,180,120,PathShape);
            using (var book=Package.Direct(FlowBook(a),None))
            {
                var n=book.Tiles[1].Drawings.Single().Shape;
                var arc=n.Paths[0].Figures[0];
                Check(n.Paths.Count==2 && n.Paths[1].Fill=="none" && !n.Paths[0].Stroke &&
                    n.Paths[1].Figures.Single().Length==25 && arc.First()==arc.Last(),"multi-path fill, stroke, cubic and close");
                Check(arc.Max(p=>p.X)>179 && arc.Max(p=>p.Y)>119 && n.TextBox.Left==45 && n.Sites.Single().Y==60,
                    "resolved arc, formula text box and connection point");
            }
            FlowCase("custom formula",a,a.Replace("val 25000","val 40000"),"形状");
            FlowCase("custom arc",a,a.Replace("swAng='cd2'","swAng='cd4'"),"形状");
            FlowCase("custom stroke",a,a.Replace("stroke='0'","stroke='1'"),"形状");
            FlowCase("equivalent formula",a,a.Replace("*/ w adj 100000","val wd4"),null);
            FlowCase("custom rounding",a,a.Replace("val 25000","val 25001"),null);
        }
    }
}
