using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string ContractPicture(string id,string text,bool altered=false,int width=25,int offset=-1)
        {
            return Create(id+".docx",z=>{
                string tag=offset<0 ? "inline" : "anchor";
                string pos=offset<0 ? "" : "<positionH relativeFrom='page'><posOffset>"+offset*12700+"</posOffset></positionH>";
                Add(z,"word/document.xml","<document xmlns='w'"+R+"><body><p><r><t>"+text+
                    "</t><drawing><"+tag+">"+pos+"<extent cx='"+width*12700+"' cy='317500'/>"+
                    "<pic><blip r:embed='i'/></pic></"+tag+"></drawing></r></p></body></document>");
                Add(z,"word/_rels/document.xml.rels","<Relationships>"+Rel("media/sign.png")+"</Relationships>");
                ImagePart(z,"word/media/sign.png",altered);
            });
        }

        static string Signature(IEnumerable<Difference> rows)
        {
            return String.Join("|",rows.Select(t=>t.Type+"/"+t.Location+"/"+t.Detail+"/"+t.Area+"/"+t.Left+"/"+t.Right));
        }

        static void Modes(string a,string b,string name,int loose,int strict,bool graphic=false)
        {
            foreach (bool reverse in new[]{false,true})
            using (var session=new RenderSession())
            {
                session.Start(new[]{a,b},None).GetAwaiter().GetResult();
                session.Swapped=reverse;
                var pair=session.DisplayRange(1,reverse,1,None).GetAwaiter().GetResult();
                var left=pair.Left;var right=pair.Right;
                try
                {
                    foreach (bool ignore in new[]{true,false})
                    {
                        pair=pair.SelectMode(ignore);
                        var entries=session.Entries(1,pair);
                        var scan=session.ScanEntries(1,ignore,None).GetAwaiter().GetResult();
                        using (var direct=session.Read(1,ignore,None).GetAwaiter().GetResult())
                        {
                            bool expected=graphic ? entries.Any(e=>e.Type==3) :
                                entries.Count==(ignore ? loose : strict) && !entries.Any(e=>e.Type==3);
                            Check(expected && left==pair.Left && right==pair.Right &&
                                Signature(entries)==Signature(scan) && Signature(entries)==Signature(session.Entries(1,direct)),
                                name+" reversed="+reverse+" ignore="+ignore+" count="+entries.Count);
                        }
                    }
                }
                finally { pair.Dispose(); }
            }
        }

        static void TestSpaceModes()
        {
            foreach (var expression in new[]{
                "=SUM(Sales[Unit Price])","=SUM(Tax Rate)","=SUM(A1:B4 B3:C5)",
                "=SUM(Sales[[#Data],[Unit Price]])","=SUM(A1:B4 '見積 1'!A1)",
                "='O''Brien 1'!B3","=\"A\"\" B\"","=SUM([Plan A.xlsx]Costs!B2)",
                "=SUM(受注 一覧)","=SUM(OFFSET(A1,0,0) B2)","=SUM(売上[単価　税込])",
                "=SUM(T['#Ref Name])","=SUM(T[Part'] Code])"})
                Check(Diff.WithoutSpaces(expression,true)==expression,"semantic whitespace "+expression);
            Check(Diff.WithoutSpaces("= SUM( A1 + B1 , 2 ) ",true)=="=SUM(A1+B1,2)","formula operator padding");
            Check(Diff.WithoutSpaces("=SUM(Tax    Rate)",true)=="=SUM(Tax Rate)","intersection canonical separator");
            var original=ContractPicture("contract0","契約番号AB");
            Modes(original,ContractPicture("contract1","契約番号A    B"),"reflow before seal",0,1);
            Modes(original,ContractPicture("contract2","契約番号A    B",true),"replaced seal and reflow",0,0,true);
            Modes(original,ContractPicture("contract3","契約番号A    B",false,55),"resized inline seal",0,0,true);
            Modes(ContractPicture("fixed1","承認済",false,25,70),ContractPicture("fixed2","承認 済",false,25,125),
                "explicit anchor move survives spacing",0,0,true);
            string row="<row r='1'><c r='A1' t='s' s='1'><v>0</v></c></row>";
            Modes(Worksheet("invoice1",row,"A1","税抜"),Worksheet("invoice2",row,"A1","税 抜",color:"228811"),
                "invoice text plus ink",1,2);
            Modes(Worksheet("price1","<row r='1'><c r='A1'><f>SUM(Sales[Unit Price])</f><v>1</v></c></row>"),
                Worksheet("price2","<row r='1'><c r='A1'><f>SUM(Sales[UnitPrice])</f><v>1</v></c></row>"),
                "structured reference with stale cached value",1,1);
            foreach (string control in new[]{"tab","br","cr"})
            foreach (bool table in new[]{false,true})
            {
                Func<bool,string> document=insert=>Create("request"+control+table+insert+".docx",z=>{
                    string body="<p><r><t>受付</t>"+(insert ? "<"+control+"/>":"")+"<t>番号</t></r></p>";
                    if (table) body="<tbl><tr><tc>"+body+"</tc></tr></tbl>";
                    Add(z,"word/document.xml","<document xmlns='w'><body>"+body+"</body></document>");
                });
                Modes(document(false),document(true),"request "+control+" table="+table,0,1);
            }
        }
    }

    sealed partial class MainWindow
    {
        internal async Task RapidModes(Action<bool,string> test)
        {
            search.Focus();search.Text="東京";spread.Focus();
            await ViewReady();
            test(list.Rows.Count==0 && through==pages,"filtered catalog starts empty");
            var left=spread.Pair.Left;
            for (int i=0;i<31;i++) ChangeSpaces();
            await ViewReady();
            test(!spaces.Active && spread.Pair.Left==left && search.Text=="東京" &&
                list.Rows.Total==4 && list.Rows.Count==1 && list.Rows[0].Matches("東京") &&
                spread.Pair.Changed && through==pages && !scanFailed,"31 rapid toggles keep filter and last mode");
            Jump(list.Rows[0]);
            ChangeSpaces();await ViewReady();
            test(list.Selection==null && spread.Selection==null && !spread.Pair.Changed &&
                list.Rows.Count==0 && list.Rows.Total==3,"selection removed after hiding whitespace");
            search.Focus();search.Text="";spread.Focus();
            ToggleRail();
            using (var entered=new ManualResetEventSlim())
            using (var release=new ManualResetEventSlim())
            {
                var gate=session.HoldReader(entered,release);
                try
                {
                    await WaitUntil(()=>entered.IsSet);
                    ChangeSpaces();
                    await Task.Delay(60);
                    test(!showRail && spread.Pair.Changed && !busy && scan!=null,"visible marks published before blocked search");
                    for (int i=0;i<20;i++) ChangeSpaces();
                    test(!busy && spread.Pair.Left==left && !spaces.Active,"rapid hidden list toggles reuse frames");
                }
                finally { release.Set(); }
                await gate;
            }
            await ViewReady();
            ToggleRail();
            test(through==pages && list.Rows.Total==4 && !scanFailed,"latest generation alone publishes hidden scan");
            ChangeSpaces();await ViewReady();
            test(spaces.Active && list.Rows.Total==3,"restored loose mode after blocked reader");
        }
    }
}
