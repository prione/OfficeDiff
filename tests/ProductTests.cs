using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string ColorExample(string name,string format,string accent,string content)
        {
            return Create(name+"."+format,z=>{
                string folder;
                if (format=="xlsx")
                {
                    folder="xl";
                    Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='色' r:id='i'/></sheets></workbook>");
                    Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                    Add(z,"xl/styles.xml","<styleSheet><fonts><font><color "+content+"/></font></fonts>"+
                        "<cellXfs><xf fontId='0'/></cellXfs></styleSheet>");
                    Add(z,"xl/worksheets/s.xml","<worksheet><dimension ref='A1:A33'/><sheetData>"+
                        "<row r='33'><c r='A33'><v>5</v></c></row></sheetData></worksheet>");
                }
                else if (format=="docx")
                {
                    folder="word";
                    Add(z,"word/document.xml","<document><body>"+content+"</body></document>");
                }
                else
                {
                    folder="ppt";
                    Add(z,"ppt/presentation.xml","<presentation"+R+"><sldId r:id='i'/></presentation>");
                    Add(z,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/a.xml")+"</Relationships>");
                    Add(z,"ppt/slides/a.xml","<sld><spTree>"+content+"</spTree></sld>");
                }
                Add(z,folder+"/theme/theme1.xml","<theme><clrScheme><accent1><srgbClr val='"+accent+"'/></accent1></clrScheme></theme>");
            });
        }

        static string WireDocument(string name,string target,string site)
        {
            return Create(name+".vsdx",z=>{
                Add(z,"visio/pages/pages.xml","<Pages"+R+"><Page ID='0'><Rel r:id='i'/></Page></Pages>");
                Add(z,"visio/pages/_rels/pages.xml.rels","<Relationships>"+Rel("a.xml")+"</Relationships>");
                string body="";
                for(int i=1;i<=4;i++)
                    body+="<Shape ID='"+i+"'><Cell N='PinX' V='"+i+"'/><Cell N='PinY' V='3'/>"+
                        "<Cell N='Width' V='1'/><Cell N='Height' V='1'/>"+
                        (i<4 ? "<Text>対象"+i+"</Text>" : "<Cell N='BeginX' V='1'/><Cell N='EndX' V='3'/>")+"</Shape>";
                Add(z,"visio/pages/a.xml","<PageContents><Shapes>"+body+"</Shapes><Connects>"+
                    "<Connect FromSheet='4' FromCell='BeginX' ToSheet='1' ToCell='PinX'/>"+
                    (target==null ? "" : "<Connect FromSheet='4' FromCell='EndX' ToSheet='"+target+"' ToCell='"+site+"'/>")+
                    "</Connects></PageContents>");
            });
        }

        static bool Consistent(string left,string right,int type,string detail=null)
        {
            using (var s=new RenderSession())
            {
                int count=s.Start(new[]{left,right},None).GetAwaiter().GetResult();
                if (s.Sheets!=null && FindSheet(s,0)!=(type<0 ? 0 : count)) return false;
                var scanned=s.ScanEntries(count,true,None).GetAwaiter().GetResult();
                using (var pair=s.DisplayRange(count,true,1,None).GetAwaiter().GetResult())
                {
                    var shown=s.Entries(count,pair);
                    return shown.Count==(type<0 ? 0 : 1) && shown.Count==scanned.Count &&
                        (type<0 || (shown[0].Type==type && (detail==null || shown[0].Matches(detail)) &&
                         scanned[0].SameTarget(shown[0]) && scanned[0].Detail==shown[0].Detail));
                }
            }
        }

        static string MergedHeader(string name,bool added)
        {
            string rows="";
            for (int i=0;i<6;i++)
            {
                if (added && i==4) rows+="<tr><tc><p><r><t>追加</t></r></p></tc><tc><p><r><t>数</t></r></p></tc></tr>";
                string merge=i==0 ? "<vMerge val='restart'/>" : i==1 ? "<vMerge/>" : "";
                rows+="<tr><tc><tcPr>"+merge+"</tcPr><p><r><t>"+(i==1 ? "" : "行"+i)+
                    "</t></r></p></tc><tc><p><r><t>値"+i+"</t></r></p></tc></tr>";
            }
            return ColorExample(name,"docx","FF0000","<tbl>"+rows+"</tbl>");
        }

        static void ReviewStructures(Action<bool,string> test)
        {
            string link="<tbl><tr><tc><p><hyperlink><r><t>原案</t></r></hyperlink></p></tc></tr></tbl>";
            test(Consistent(ColorExample("hyperA","docx","123456",link),
                ColorExample("hyperB","docx","123456",link.Replace("原案","改訂")),0,"原案 → 改訂"),
                "Word table includes hyperlink text");
            string insert=link.Replace("hyperlink","ins");
            test(Consistent(ColorExample("insertA","docx","123456",insert),
                ColorExample("insertB","docx","123456",insert.Replace("原案","改訂")),0,"原案 → 改訂"),
                "Word table includes inserted text");
            string removed=link.Replace("hyperlink","del");
            test(Consistent(ColorExample("deleteA","docx","123456",removed),
                ColorExample("deleteB","docx","123456",removed.Replace("原案","改訂")),-1),
                "Word table excludes deleted text");
            try
            {
                using (var s=new RenderSession())
                {
                    s.Start(new[]{MergedHeader("mergedA",false),MergedHeader("mergedB",true)},None).GetAwaiter().GetResult();
                    var edits=s.ScanEntries(1,true,None).GetAwaiter().GetResult();
                    test(edits.Count==2 && edits.All(e=>e.Structure) && edits.Any(e=>e.Matches("追加")),
                        "Word first column vertical merge plus row insertion");
                }
            }
            catch (Exception e)
            {
                Console.WriteLine(e.GetBaseException().ToString());
                test(false,"Word first column vertical merge plus row insertion");
            }
            string a=Worksheet("refA","<row r='1'><c r='a1'><v>1</v></c></row>","A1");
            string b=Worksheet("refB","<row r='1'><c r='A1'><v>1</v></c></row>","A1");
            try { test(Consistent(a,b,-1),"Excel upper and lower case references resolve to same cell"); }
            catch (Exception e) { Console.WriteLine(e.GetBaseException().Message);test(false,"Excel upper and lower case references resolve to same cell"); }
            string inherited="<sp><nvSpPr><ph type='title'/></nvSpPr><txBody><p><pPr><defRPr>"+
                "<solidFill><srgbClr val='FF0000'/></solidFill></defRPr></pPr><r><t>確認</t></r></p></txBody></sp>";
            test(Consistent(ColorExample("defaultA","pptx","123456",inherited),
                ColorExample("defaultB","pptx","123456",inherited.Replace("FF0000","0000FF")),1),
                "PowerPoint paragraph default ink");
        }

        static void TestProduct()
        {
            var failed=new List<string>();
            Action<bool,string> test=(ok,label)=>{
                if (ok) Check(true,label);
                else { failed.Add(label);Console.WriteLine("FAIL "+label); }
            };
            ReviewStructures(test);
            string para="<p><r><rPr><color val='111111' themeColor='accent1'/></rPr><t>本文</t></r></p>";
            string slide="<sp><nvSpPr><ph type='title'/></nvSpPr><txBody><p><r><rPr><solidFill>"+
                "<schemeClr val='accent1'/></solidFill></rPr><t>発注</t></r></p></txBody></sp>";
            int serial=0;
            Action<string,string,string> theme=(ext,content,label)=>{
                string a=ColorExample("toneA"+(++serial),ext,"F03030",content);
                string b=ColorExample("toneB"+serial,ext,"3070B0",content);
                test(Consistent(a,b,1),label+" theme changed, same text");
                test(Consistent(a,a,-1),label+" identical theme");
            };
            theme("xlsx","theme='4'","Excel A33");
            theme("docx",para,"Word body");
            theme("docx","<tbl><tr><tc>"+para+"</tc></tr></tbl>","Word table");
            theme("pptx",slide,"PowerPoint placeholder");
            string indexed=ColorExample("indexed","xlsx","FF0000","indexed='10'");
            test(Consistent(indexed,ColorExample("indexed2","xlsx","FF0000","rgb='FFFF0000'"),-1),
                "Excel indexed color equals explicit RGB");
            string normal=ColorExample("plain","pptx","FF0000",slide);
            string alt=ColorExample("alt","pptx","FF0000","<AlternateContent><Choice>"+slide+
                "</Choice><Fallback>"+slide.Replace("発注","代替")+"</Fallback></AlternateContent>");
            test(Consistent(normal,alt,-1),"PowerPoint reads one compatible representation");
            string original=WireDocument("before","2","PinX");
            test(Consistent(original,WireDocument("reconnect","3","PinX"),4,"対象2 → 対象3"),"Visio endpoint changed at same coordinates");
            test(Consistent(original,WireDocument("site","2","Connections.X1"),4,"接続点"),"Visio connection site changed");
            test(Consistent(original,WireDocument("remove",null,null),4,"未接続"),"Visio endpoint detached");
            test(Consistent(original,original,-1),"Visio unchanged connection");

            var input=new[]{EditableBook("基準 版",2,"10"),EditableBook("作業 用",2,"11"),"",""};
            string wrong=Path.Combine(dir,"名前違い.docx");
            File.Copy(input[1],wrong);
            Exception error=null;
            using (var form=new MainWindow(input,new MainWindow.Launch(input)))
            {
                form.Shown+=async delegate {
                    try { await form.CheckProductPaths(input,wrong,test); }
                    catch (Exception ex) { error=ex; }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            if (error!=null) throw error;
            if (failed.Count>0) throw new Exception(failed.Count+" product checks failed");
        }
    }

    sealed partial class MainWindow
    {
        internal async Task CheckProductPaths(string[] input,string wrong,Action<bool,string> test)
        {
            await ViewReady();
            test(!edit[0].Enabled && names[0].Text==Path.GetFileName(input[0]) &&
                names[1].Text==Path.GetFileName(input[1]),"empty SVN labels use filenames without granting BASE edit");
            var calls=new List<string>();
            launchOffice=calls.Add;
            AcceptFiles(new[]{wrong},1);
            await ViewReady();
            EditFile(1);
            test(Viewing && session.Kind=="Excel" && !edit[1].Enabled && calls.Count==0,
                "mislabeled file compares by content but cannot launch wrong editor");
            Home();
            AcceptFiles(new[]{input[1]},1);
            test(!Viewing && files[0]==null && files[1]==input[1],"first drop into right slot");
            AcceptFiles(new[]{input[0]},-1);
            await ViewReady();
            test(Viewing && edit.All(b=>b.Enabled) && files[0]==input[0],"local two-step selection works in either order");
            File.SetAttributes(input[1],FileAttributes.ReadOnly);
            try
            {
                calls.Clear();
                EditFile(1);
                test(!edit[1].Enabled && calls.Count==0,"revoked edit right rechecked at click");
            }
            finally { File.SetAttributes(input[1],FileAttributes.Normal); }
            Home();
            test(!Viewing && session==null && watched.Count==0 && scan==null && list.Rows.Total==0,"close clears session, monitors and results");
        }
    }
}
