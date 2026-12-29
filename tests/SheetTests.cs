using System;
using System.Threading;

namespace OfficeDiff
{
    static partial class Tests
    {
        static readonly CancellationToken None=CancellationToken.None;

        static string Worksheet(string name,string data,string last="",string text="ABC",
            string edge="",string fill="FFFFFF",string color="000000",int picture=-1)
        {
            return Create(name+".xlsx",z => {
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='試験' r:id='i'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                Add(z,"xl/worksheets/s.xml","<worksheet xmlns='urn:sheet' xmlns:p='urn:sheet'>"+
                    (last=="" ? "" : "<dimension ref='A1:"+last+"'/>")+"<sheetData>"+data+"</sheetData></worksheet>");
                Add(z,"xl/sharedStrings.xml","<sst><si><t>"+text+"</t></si></sst>");
                Add(z,"xl/styles.xml","<styleSheet><fonts><font/><font><color rgb='"+color+"'/></font></fonts>"+
                    "<borders><border/><border><bottom style='"+edge+"'><color rgb='336699'/></bottom></border></borders>"+
                    "<fills><fill/><fill><patternFill><fgColor rgb='"+fill+"'/></patternFill></fill></fills>"+
                    "<cellXfs><xf/><xf borderId='1' fillId='1' fontId='1'/></cellXfs></styleSheet>");
                if (picture<0) return;
                Add(z,"xl/worksheets/_rels/s.xml.rels","<Relationships>"+Rel("../drawings/a.xml")+"</Relationships>");
                Add(z,"xl/drawings/a.xml","<drawing"+R+"><oneCellAnchor><from><col>0</col><row>34</row></from>"+
                    "<ext cx='1200000' cy='900000'/><blip r:embed='i'/></oneCellAnchor></drawing>");
                Add(z,"xl/drawings/_rels/a.xml.rels","<Relationships>"+Rel("../media/img.png")+"</Relationships>");
                ImagePart(z,"xl/media/img.png",picture==1);
            });
        }

        static int FindSheet(RenderSession s,int from=1,int step=1,bool ignore=true)
        {
            return s.FindSheet(from,step,ignore,true,None,null).GetAwaiter().GetResult();
        }

        static void TestSheetSearch()
        {
            string rows="<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>"+
                "<row r=\"33\"><c r=\"A33\" t=\"s\" s=\"1\"><v>0</v></c></row>"+
                "<row r=\"97\"><c r=\"A97\"><f>1+1</f><v>2</v></c></row>";
            string a=Worksheet("plain",rows,"A97",picture:0);
            string b=Worksheet("spaces",rows.Replace("1+1","1+2"),"A97","A　B C",picture:0);
            using (var s=new RenderSession())
            {
                s.Start(new[]{a,b},None).GetAwaiter().GetResult();
                Check(FindSheet(s)==4,"ignore spaces then find formula with equal cached result");
                Check(FindSheet(s,1,1,false)==2,"strict search resolves shared strings with identical row XML");
                Check(FindSheet(s,4,-1,false)==2 && FindSheet(s,4,-1)==0,"backward search and separate option caches");
                CheckScanEntries(s,4,true);
                CheckScanEntries(s,2,false);
                using (var p=s.Read(4,true,None).GetAwaiter().GetResult())
                    Check(p.After.Text.Count==1 && p.After.Graphics.Count==0,"formula search agrees with rendered marks");
                using (var p=s.Read(3,true,None).GetAwaiter().GetResult())
                    Check(!p.Changed && p.Left.Cells[0]==null,"missing rows remain empty");
            }
            string[] files={
                Worksheet("border",rows,"A97",edge:"thin",picture:0),
                Worksheet("fill",rows,"A97",fill:"FFE680",picture:0),
                Worksheet("color",rows,"A97",color:"CC0000",picture:0),
                Worksheet("picture",rows,"A97",picture:1),
                Worksheet("unchanged",rows,"A97",picture:0),
                Worksheet("combined",rows,"A97",edge:"medium",picture:1),
                Worksheet("removed",rows,"A97")
            };
            for (int i=0;i<files.Length;i++)
                using (var s=new RenderSession())
                {
                    s.Start(new[]{a,files[i]},None).GetAwaiter().GetResult();
                    Check(FindSheet(s)==(i==4 ? 0 : 2),"preflight "+i);
                    CheckScanEntries(s,2,true);
                    using (var p=s.Read(2,true,None).GetAwaiter().GetResult())
                        Check((p.After.Formatting.Count==1)==(i==0 || i==1 || i==5) &&
                            (p.After.Colors.Count==1)==(i==2) && (p.After.Graphics.Count>0)==(i==3 || i==5 || i==6) &&
                            p.Changed==(i!=4),"separate borders, fill, text color and images "+i);
                }
            string sparse="<row r=\"1\"><c r=\"A1\"><v>0</v></c></row>"+
                "<row r=\"1048576\"><c r=\"XFD1048576\"><v>12</v></c></row>";
            using (var s=new RenderSession())
            {
                s.Start(new[]{Worksheet("cornerA",sparse,"XFD1048576"),
                    Worksheet("cornerB",sparse.Replace(">12<",">15<"),"XFD1048576")},None).GetAwaiter().GetResult();
                Check(s.Pages==2 && FindSheet(s)==2,"sparse maximum row and column");
                CheckScanEntries(s,2,true);
                using (var p=s.Read(2,true,None).GetAwaiter().GetResult())
                    Check(p.Right.Cells[375].Value=="15","last Excel address");
            }
            using (var s=new RenderSession())
            {
                s.Start(new[]{Worksheet("original",rows,"A97"),
                    Worksheet("styled",rows,"A97",edge:"thin",fill:"FFE680",color:"CC0000")},None).GetAwaiter().GetResult();
                CheckScanEntries(s,2,true);
                s.Swapped=true;
                CheckScanEntries(s,2,true);
            }
            string unusual="<row><c><v>1</v></c></row><!-- <row r=\"99\"> -->"+
                "<p:row r='33'><p:c r='A33' t='inlineStr'><p:is><p:t><![CDATA[購入 & <row>]]></p:t></p:is></p:c></p:row>";
            using (var s=new RenderSession())
            {
                s.Start(new[]{Worksheet("namespaces",unusual),Worksheet("entities",unusual.Replace("購入","注文"))},None)
                    .GetAwaiter().GetResult();
                Check(s.Pages==2 && FindSheet(s)==2,"namespace, omitted addresses, CDATA and comments");
                using (var p=s.Read(2,true,None).GetAwaiter().GetResult())
                    Check(p.Left.Cells[0].Value=="購入 & <row>","streaming fallback preserves markup as text");
            }
        }

        static void TestRowIndex()
        {
            // Split the row start over the scanner's 32-byte lookahead seam.
            const string header="<worksheet xmlns='urn:sheet' xmlns:p='urn:sheet'><dimension ref='A1:A65'/><sheetData>";
            string seam=new string(' ',2*128*1024-34-header.Length)+
                "<row r=\"33\"><c r=\"A33\"><v>61</v></c></row>"+new string(' ',150000)+
                "<row r=\"65\"><c r=\"A65\"><v>91</v></c></row>";
            using (var s=new RenderSession())
            {
                s.Start(new[]{Worksheet("seamA",seam,"A65"),Worksheet("seamB",seam.Replace(">61<",">63<"),"A65")},None).Wait();
                Check(FindSheet(s)==2 && FindSheet(s,2)==0,"block seam indexes each row exactly once");
            }
            string rows="<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>"+
                "<row r=\"33\"><c r=\"M33\"><v>5</v></c></row>"+
                new string(' ',3*1024*1024)+"<row r=\"65\"><c r=\"M65\"><v>9</v></c></row>";
            using (var s=new RenderSession())
            {
                s.Open(new[]{Worksheet("largeA",rows),Worksheet("largeB",rows.Replace(">9<",">8<"))},None,true)
                    .GetAwaiter().GetResult();
                Check(s.PendingRows,"preview does not require full dimensionless input");
                using (var p=s.Read(1,true,None).GetAwaiter().GetResult())
                    Check(p.Left.Cells[0].Value=="1","first range before indexing completes");
                try
                {
                    s.FinishRows(new CancellationToken(true)).GetAwaiter().GetResult();
                    throw new Exception("cancellation ignored");
                }
                catch (OperationCanceledException) { Check(s.PendingRows,"cancel retains preview"); }
                s.FinishRows(None).GetAwaiter().GetResult();
                Check(!s.PendingRows && s.Pages==6 && FindSheet(s)==6,"resume and find last horizontal tile");
                using (var end=s.Read(6,true,None).GetAwaiter().GetResult())
                using (var mid=s.Read(4,true,None).GetAwaiter().GetResult())
                using (var again=s.Read(6,true,None).GetAwaiter().GetResult())
                    Check(mid.Left.Cells[0].Value=="5" && !mid.Changed && end.Changed && again.Changed,
                        "revisit cached rows in either direction");
            }
        }
    }
}
