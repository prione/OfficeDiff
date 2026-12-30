using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string EditableBook(string name,int firstRows,string value)
        {
            return Create(name+".xlsx",z=>{
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='前' r:id='a'/>"+
                    "<sheet name='作業' r:id='b'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/a.xml","a")+Rel("worksheets/b.xml","b")+"</Relationships>");
                Add(z,"xl/worksheets/a.xml","<worksheet><dimension ref='A1:A"+firstRows+"'/><sheetData>"+
                    "<row r='1'><c r='A1'><v>1</v></c></row></sheetData></worksheet>");
                Add(z,"xl/worksheets/b.xml","<worksheet><dimension ref='A1:N71'/><sheetData>"+
                    "<row r='71'><c r='N71'><v>"+value+"</v></c></row></sheetData></worksheet>");
            });
        }

        static void TestEdit()
        {
            foreach (string ext in new[]{"xls","doc","ppt","vsd"})
                Check(OfficeEditor.ProgramFor("a."+ext)!=null &&
                    OfficeEditor.ProgramFor("a."+ext)==OfficeEditor.ProgramFor("a."+ext.ToUpperInvariant()+"X") &&
                    OfficeEditor.ProgramFor("a."+ext)==OfficeEditor.ProgramFor("a."+ext+"m"),ext+" Office editor association");
            Check(OfficeEditor.ProgramFor("a.exe")==null && OfficeEditor.ProgramFor("\0left.xlsx")==null,"block non-documents and samples");
            var files=new[]{EditableBook("前 版",1,"200"),EditableBook("作業 コピー",1,"201"),"BASE","作業コピー"};
            string[] changes={EditableBook("saveA",66,"202"),EditableBook("saveB",66,"203"),EditableBook("saveC",66,"200")};
            Exception error=null;
            using (var window=new MainWindow(files))
            {
                window.Shown+=async delegate {
                    try { await window.ExerciseSaves(files,changes,Check); }
                    catch (Exception e) { error=e; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (error!=null) throw error;
        }
    }

    sealed partial class MainWindow
    {
        internal async Task ExerciseSaves(string[] paths,string[] changes,Action<bool,string> check)
        {
            var calls=new List<string>();
            launchOffice=calls.Add;
            await WaitUntil(()=>!busy && scan==null);
            check(calls.Count==0 && saveTimer==null && !edit[0].Enabled && edit[1].Enabled,"comparison alone launches nothing, SVN base protected");
            Swap();
            await WaitUntil(()=>!busy && scan==null);
            check(edit[0].Enabled && !edit[1].Enabled && swapped,"SVN protection follows swapped file");
            Jump(list.Rows[0]);
            await WaitUntil(()=>!busy && scan==null);
            search.Focus();search.Text="N71";
            spread.Focus();
            SetZoom(SheetPercents.Length-1);
            spread.ScrollToPosition(new Point(12*spread.CellW+109,64*spread.CellH+83),true);
            await WaitUntil(()=>!spread.LoadingRange);
            spread.Refresh();
            var expected=spread.ScrollOffset;
            int before=current;
            ChangeSpaces();await ViewReady();
            check(!spaces.Active && spread.ScrollOffset==expected && search.Text=="N71","strict mode retains pre-edit zoom position and filter");
            var first=session;
            edit[0].PerformClick();
            check(calls.SequenceEqual(new[]{paths[1]}) && watched.Count==1,"edit only the selected working copy");
            File.Replace(changes[0],paths[1],null);
            await WaitUntil(()=>session!=first && !busy && scan==null);
            check(!spaces.Active && current==before+2 && sheets.Text=="作業" && spread.Zoom==3 && zoomIndex==SheetPercents.Length-1 &&
                spread.ScrollOffset==expected,"atomic save retains Excel region, zoom and both pan offsets");
            check(swapped && search.Text=="N71" && list.Rows.Count==1 && list.Rows[0].Detail=="202 → 200","updated data, orientation and filter");
            closePanel.PerformClick();
            var second=session;
            File.WriteAllText(paths[1],"incomplete file");
            await WaitUntil(()=>saveFailures>0);
            check(Viewing && session==second,"partial write leaves old view intact");
            File.WriteAllBytes(paths[1],File.ReadAllBytes(changes[1]));
            await Task.Delay(60);
            File.WriteAllBytes(paths[1],File.ReadAllBytes(changes[2]));
            await WaitUntil(()=>session!=second && !busy && scan==null);
            check(!showRail && list.Rows.Total==0 && through==pages && spread.Zoom==3 && calls.Count==1,
                "rapid overwrite uses latest save with rail hidden, no relaunch");
            Home();
            check(saveTimer==null && watched.Count==0,"stop all watches on home");
            AcceptFiles(paths.Take(2).ToArray(),-1);
            await WaitUntil(()=>!busy && scan==null);
            check(edit.All(e=>e.Enabled),"ordinary local files editable on both sides");
            edit[0].PerformClick();edit[1].PerformClick();
            check(watched.Count==2 && calls.Skip(1).SequenceEqual(paths.Take(2)),"both local paths passed to editor");
            Home();Sample();
            await WaitUntil(()=>!busy && scan==null);
            check(!edit.Any(e=>e.Enabled) && watched.Count==0,"embedded samples cannot be edited");
        }
    }
}
