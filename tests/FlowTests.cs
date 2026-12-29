using System;
using System.Drawing;
using System.Linq;

namespace OfficeDiff
{
    static partial class Tests
    {
        const string NodeA="<sp><nvSpPr><cNvPr id='2' name='A'/></nvSpPr><spPr><xfrm flipH='0'/>"+
            "<prstGeom prst='flowChartProcess'/><solidFill><srgbClr val='D2EAFE'/></solidFill>"+
            "<ln w='12700'><solidFill><srgbClr val='125682'/></solidFill><prstDash val='solid'/></ln></spPr>"+
            "<txBody><p><r><rPr><solidFill><srgbClr val='123456'/></solidFill></rPr><t>申請</t></r></p></txBody></sp>";
        const string GroupStart="<grpSp><nvGrpSpPr><cNvPr id='7' name='group'/></nvGrpSpPr><grpSpPr><xfrm>"+
            "<off x='127000' y='127000'/><ext cx='1270000' cy='635000'/>"+
            "<chOff x='127000' y='127000'/><chExt cx='1270000' cy='635000'/></xfrm></grpSpPr>";
        const string Connector="<cxnSp><nvCxnSpPr><cNvPr id='5' name='branch'/><cNvCxnSpPr>"+
            "<stCxn id='2' idx='2'/><endCxn id='3' idx='0'/></cNvCxnSpPr></nvCxnSpPr>"+
            "<spPr><prstGeom prst='bentConnector3'/><ln w='25400'><tailEnd type='triangle'/></ln></spPr></cxnSp>";

        static string At(int x,int y,int w,int h,string node)
        {
            return "<absoluteAnchor><pos x='"+x*12700+"' y='"+y*12700+"'/><ext cx='"+w*12700+"' cy='"+h*12700+"'/>"+
                node+"</absoluteAnchor>";
        }

        static string FlowBook(string art)
        {
            return Create(Guid.NewGuid()+".xlsx",z=>{
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='業務' r:id='i'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                Add(z,"xl/worksheets/s.xml","<worksheet><dimension ref='A1:L64'/><sheetData/></worksheet>");
                Add(z,"xl/worksheets/_rels/s.xml.rels","<Relationships>"+Rel("../drawings/d.xml")+"</Relationships>");
                Add(z,"xl/drawings/d.xml","<wsDr>"+art+"</wsDr>");
            });
        }

        static void FlowCase(string name,string a,string b,string reason,int count=1,bool ignore=true)
        {
            using (var session=new RenderSession())
            {
                session.Start(new[]{FlowBook(a),FlowBook(b)},None).GetAwaiter().GetResult();
                Check(FindSheet(session,1,1,ignore)==(reason==null ? 0 : 2),name+" search");
                using (var pair=session.Read(2,ignore,None).GetAwaiter().GetResult())
                {
                    Check(reason==null ? !pair.Changed : pair.Changed && pair.FlowEdits!=null &&
                        pair.FlowEdits.Count==count && pair.FlowEdits.Any(e=>e.Topic.Contains(reason)),name+" displayed");
                    if (name=="link only")
                    {
                        var item=pair.FlowEdits.Single();
                        Check(item.Old=="承認" && item.New=="却下" && item.Type==4 &&
                            pair.Before.Connections.Count==1 && pair.After.Graphics.Count==0,
                            "directed target with identical geometry, no duplicate image diff");
                        var row=session.Entries(2,pair).Single();
                        Check(row.Type==4 && row.Detail.Contains("接続先") && row.Detail.Contains("承認 → 却下") &&
                            QuickCanvas.Trace(pair.Before.Wires[Tuple.Create(4,row.Left)],pair.Left).Length>=2 &&
                            QuickCanvas.Trace(pair.After.Wires[Tuple.Create(4,row.Right)],pair.Right).Length>=2,
                            "list entry points to both connector traces");
                        using (var before=new System.IO.MemoryStream())
                        using (var after=new System.IO.MemoryStream())
                        {
                            pair.Left.Page.Save(before,System.Drawing.Imaging.ImageFormat.Png);
                            pair.Right.Page.Save(after,System.Drawing.Imaging.ImageFormat.Png);
                            Check(before.ToArray().SequenceEqual(after.ToArray()),"rewiring with identical page bitmaps");
                        }
                    }
                }
                if (name=="link only")
                {
                    session.Swapped=true;
                    using (var pair=session.Read(2,ignore,None).GetAwaiter().GetResult())
                        Check(pair.FlowEdits.Single().Old=="却下","reverse connector direction of comparison");
                }
            }
        }

        static void TestFlows()
        {
            string a=At(70,640,100,44,NodeA);
            // Source and targets intentionally follow the connector. Both targets
            // share an identical bounding box, so no pixel test can see a rewire.
            string b=At(360,820,100,44,NodeA.Replace("id='2' name='A'","id='3' name='B'").Replace("申請","承認"));
            string c=At(360,820,100,44,NodeA.Replace("id='2' name='A'","id='4' name='C'").Replace("申請","却下"));
            string line=At(120,684,290,136,Connector);
            string flow=line+a+b+c;
            FlowCase("link only",flow,flow.Replace("endCxn id='3'","endCxn id='4'"),"接続先");
            FlowCase("source",flow,flow.Replace("stCxn id='2'","stCxn id='4'"),"接続元");
            FlowCase("port",flow,flow.Replace("idx='0'","idx='1'"),"接続先の接続点");
            FlowCase("disconnect",flow,flow.Replace("<endCxn id='3' idx='0'/>",""),"接続先");
            FlowCase("ids remapped",flow,flow.Replace("id='3'","id='31'").Replace("id='2'","id='42'"),null);
            FlowCase("arrowhead",flow,flow.Replace("triangle","stealth"),"矢印");
            FlowCase("curve",flow,flow.Replace("bentConnector3","curvedConnector4"),"線の経路");
            FlowCase("vertical wire","",At(200,750,0,100,Connector),"接続線を追加");
            FlowCase("horizontal wire",At(200,750,100,0,Connector),"","接続線を削除");
            FlowCase("z-order",flow,line+a+c+b,"重なり順",2);
            FlowCase("insert below",a+b,c+a+b,"図形を追加");
            FlowCase("diamond",a,a.Replace("flowChartProcess","flowChartDecision"),"形状");
            FlowCase("ellipse",a,a.Replace("flowChartProcess","ellipse"),"形状");
            FlowCase("fill",a,a.Replace("D2EAFE","EFA672"),"塗りつぶし");
            FlowCase("stroke",a,a.Replace("125682","AB12C2"),"線色");
            FlowCase("weight",a,a.Replace("w='12700'","w='38100'"),"線幅");
            FlowCase("dash",a,a.Replace("val='solid'","val='dashDot'"),"線種");
            FlowCase("flip",a,a.Replace("flipH='0'","flipH='1'"),"反転");
            FlowCase("rotation",a,a.Replace("flipH='0'","rot='1800000'"),"回転");
            FlowCase("noise",a,At(71,641,100,44,NodeA),null);
            FlowCase("moved",a,At(74,640,100,44,NodeA),"位置");
            FlowCase("whitespace",a,a.Replace("申請","申　請"),null);
            FlowCase("strict text",a,a.Replace("申請","申　請"),"図形内",1,false);
            FlowCase("font color",a,a.Replace("123456","FE0A20"),"図形内");
            string child=NodeA.Replace("<xfrm flipH='0'/>","<xfrm><off x='127000' y='127000'/>"+
                "<ext cx='508000' cy='254000'/></xfrm>");
            string group=At(180,700,200,100,GroupStart+GroupStart.Replace("id='7'","id='8'")+
                child.Replace("id='2'","id='6'").Replace("申請","受付")+child+"</grpSp></grpSp>");
            FlowCase("nested group",group,group.Replace("申請","完了"),"図形内");
            using (var book=Package.Direct(FlowBook(group),None))
            {
                var r=book.Tiles[1].Drawings.Last().Bounds;
                Check(Math.Abs(r.Left-180)<.01 && Math.Abs(r.Top-700)<.01 && Math.Abs(r.Width-80)<.01,
                    "nested group child origin and extent");
            }
        }
    }
}
