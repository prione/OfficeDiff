using System.Linq;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string EntryBook(bool revised)
        {
            // TortoiseSVN may give the viewer temporary filenames.
            return Create(revised ? "新 版.tmp" : "旧 版.tmp",z=>{
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='東京' r:id='a'/>"+
                    "<sheet name='大阪' r:id='b'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/a.xml","a")+
                    Rel("worksheets/b.xml","b")+"</Relationships>");
                Add(z,"xl/worksheets/a.xml","<worksheet><dimension ref='A1:A1'/><sheetData>"+
                    "<row r='1'><c r='A1' t='inlineStr'><is><t>"+(revised ? "A　B" : "AB")+
                    "</t></is></c></row></sheetData></worksheet>");
                var cells=revised ? "<c r='N71'><v>778</v></c><c r='O71'><v>13</v></c>" :
                    "<c r='M71'><v>12</v></c><c r='N71'><v>777</v></c>";
                Add(z,"xl/worksheets/b.xml","<worksheet><dimension ref='A1:O71'/><sheetData>"+
                    "<row r='71'>"+cells+"</row></sheetData></worksheet>");
            });
        }

        static void TestEntries()
        {
            using (var session=new RenderSession())
            {
                session.Start(new[]{EntryBook(false),EntryBook(true)},None).GetAwaiter().GetResult();
                Check(FindSheet(session,0)==7 && FindSheet(session,0,1,false)==1 && FindSheet(session,7)==0,
                    "multi-sheet navigation with an initial whitespace-only change");
                using (var pair=session.Read(7,true,None).GetAwaiter().GetResult())
                {
                    var list=session.Entries(7,pair);
                    Check(list.Count==3 && list.All(x=>x.Page==7 && x.Matches("大阪") && x.Matches("文字・値")),
                        "list filters by sheet and kind");
                    var del=list.Single(x=>x.Matches("M71"));
                    var edit=list.Single(x=>x.Matches("n71") && x.Matches("777"));
                    var add=list.Single(x=>x.Matches("O71"));
                    Check(del.Left==0 && del.Right==-1 && del.Detail=="12 → 空欄","deletion targets left cell only");
                    Check(edit.Left==1 && edit.Right==0 && edit.Detail=="777 → 778","two distinct jump indices for one edit");
                    Check(add.Left==-1 && add.Right==1 && add.Detail=="空欄 → 13","addition targets right cell only");
                }
                session.Swapped=true;
                using (var pair=session.Read(7,true,None).GetAwaiter().GetResult())
                    Check(session.Entries(7,pair).Single(x=>x.Matches("N71")).Detail=="778 → 777","reversed change details");
            }
            using (var session=new RenderSession())
            {
                session.Start(new[]{"\0left.xlsx","\0right.xlsx"},None).GetAwaiter().GetResult();
                using (var pair=session.Read(1,true,None).GetAwaiter().GetResult())
                    Check(session.Entries(1,pair).Any(x=>x.Matches("420 → 480")),"embedded sample without external files");
            }
        }
    }
}
