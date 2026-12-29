using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        // Fail writes to the cache only. The device and its other users are unaffected.
        sealed class LimitedFile : MemoryStream
        {
            public bool Full;
            public override void Write(byte[] data,int pos,int length)
            {
                if (Full) throw new IOException("test storage full");
                base.Write(data,pos,length);
            }
            public override void WriteByte(byte value)
            {
                if (Full) throw new IOException("test storage full");
                base.WriteByte(value);
            }
        }

        static void ReviewCache(Action<bool,string> test)
        {
            using (var rows=new DifferenceStore())
            {
                var storage=new LimitedFile();
                typeof(DifferenceStore).GetField("file",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(rows,storage);
                for (int p=1;p<=5;p++) rows.Add(p,Group(p,1024));
                storage.Full=true;
                bool failed=false;
                try { rows.Add(6,Group(6,1024)); } catch (IOException) { failed=true; }
                test(failed && rows.Count==5120 && rows.Total==5120,"full cache never publishes an incomplete block");
                bool visible=false;
                try { visible=rows[0].Page==1 && rows.Adjacent(2,-1).Page==1 && rows.IndexOf(rows[0])==0; }
                catch (IOException) {}
                test(visible,"full cache still supports painting, F3 and selection");
                storage.Full=false;
                rows.Add(6,Group(6,1024));
                test(rows.Total==6144 && rows[0].Page==1 && rows[6143].Page==6,"cache recovers without a duplicate");
                rows.Clear();
                test(!storage.CanRead && rows.Cached==0,"cache file closed on reset");
            }
        }

        static string SparseMerge(string name,string range)
        {
            return Create(name+".xlsx",z=>{
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='表' r:id='i'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                Add(z,"xl/worksheets/s.xml","<worksheet><dimension ref='A1:XFD1048576'/><sheetData>"+
                    "<row r=\"1\"><c r=\"A1\"><v>5</v></c></row></sheetData><mergeCells>"+
                    "<mergeCell ref='"+range+"'/></mergeCells></worksheet>");
            });
        }
        static void TestReview()
        {
            var failures=new List<string>();
            Action<bool,string> test=(ok,name)=>{
                if (ok) Check(true,name);
                else { failures.Add(name);Console.WriteLine("FAIL "+name); }
            };
            ReviewCache(test);
            var merge=new[]{SparseMerge("smallMerge","AE500:AF501"),SparseMerge("bigMerge","AE500:AG501")};
            using (var session=new RenderSession())
            {
                session.Start(merge,None).GetAwaiter().GetResult();
                int n=FindSheet(session,0);
                var items=n==0 ? new List<Difference>() : session.ScanEntries(n,true,None).Result;
                test(n==2 && items.Count==1 && items[0].Structure && items[0].Matches("2×2") &&
                    items[0].Matches("3×2"),"sparse sheet retains a changed merge without a cell value");
                if (n>0) CheckScanEntries(session,n,true);
            }
            var files=new[]{EditableBook("rev base",5,"1"),EditableBook("rev work",5,"1"),"-- old","-- new"};
            var launch=new MainWindow.Launch(files);
            var token=launch.Source.Token;
            using (var early=new MainWindow(files,launch)) {}
            test(token.IsCancellationRequested,"disposing before Shown cancels startup");
            if (!token.IsCancellationRequested)
            {
                launch.Source.Cancel();
                try { launch.First.GetAwaiter().GetResult().Dispose(); } catch (OperationCanceledException) {}
                launch.Owner.Dispose();
                launch.Source.Dispose();
            }
            Exception error=null;
            using (var window=new MainWindow(files,new MainWindow.Launch(files)))
            {
                string updated=EditableBook("rev overwrite",5,"8");
                window.Shown+=async delegate {
                    try { await window.ReviewWindow(test,files,updated); }
                    catch (Exception e) { error=e; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (error!=null) throw error;
            if (failures.Count>0) throw new Exception(failures.Count+" failed review checks");
        }
    }

    sealed partial class MainWindow
    {
        void CheckComparisonLayout(Action<bool,string> test)
        {
            var originalSize=Size;
            var originalMinimum=MinimumSize;
            MinimumSize=new System.Drawing.Size(D(640),D(460));
            var tools=new Control[]{homeButton,open,spaces,mask,zoom,panel,svn,theme};
            foreach (var size in new[]{originalSize,originalMinimum,MinimumSize})
            {
                Size=size;
                var label=" at "+ClientSize.Width+"x"+ClientSize.Height;
                test(tools.All(b=>b.Visible && b.Top==open.Top && b.Bottom<=D(48)
                    && !String.IsNullOrEmpty(b.AccessibleName)) &&
                    tools.Zip(tools.Skip(1),(a,b)=>a.Right<=b.Left).All(ok=>ok) &&
                    tools.Last().Right<=ClientSize.Width,"one accessible toolbar without overlaps"+label);
                test(spread.Top<=D(90) && spread.Height>=ClientSize.Height-D(178) &&
                    names.All(b=>b.Visible && b.Bottom<=spread.Top) && edit.All(b=>b.Bottom<=spread.Top)
                    && spread.Bottom<forward.Top && next.Right<=back.Left,"expanded document area"+label);
                test(list.Visible && closePanel.Bottom<=search.Top && search.Bottom<list.Top &&
                    list.Left>spread.Right && list.Right==ClientSize.Width,"list and search outside the document"+label);
                panel.PerformClick();
                test(!list.Visible && !search.Visible && spread.Width==ClientSize.Width,
                    "hiding the list expands the pages to the window width"+label);
                panel.PerformClick();
            }
            MinimumSize=originalMinimum;
            Size=originalSize;
            theme.PerformClick();
            test(Style.Dark && !ShowIcon && !Text.Contains(" |   OfficeDiff") &&
                Controls.Cast<Control>().All(c=>c.Text!="OfficeDiff"),"no branded row in dark mode");
            theme.PerformClick();
        }

        internal async Task ReviewWindow(Action<bool,string> test,string[] paths,string updated)
        {
            var calls=new List<string>();
            launchOffice=calls.Add;
            await WaitUntil(()=>!busy && scan==null);
            CheckComparisonLayout(test);
            edit[0].PerformClick();
            test(calls.Count==0 && !edit[0].Enabled && edit[1].Enabled && names[0].Text==paths[2],
                "SVN BASE stays protected for a label starting with two dashes");
            StopWatching();calls.Clear();
            File.SetAttributes(paths[1],FileAttributes.ReadOnly);
            try
            {
                RefreshSaved(true);
                await WaitUntil(()=>!busy && !checking && scan==null);
                test(!edit[1].Enabled,"read-only attribute disables editing on refresh");
            }
            finally { File.SetAttributes(paths[1],FileAttributes.Normal); }
            RefreshSaved(true);
            await WaitUntil(()=>!busy && !checking && scan==null);
            test(edit[1].Enabled,"restoring write access re-enables editing");
            edit[1].PerformClick();
            test(watched.Count==1 && calls.SequenceEqual(new[]{paths[1]}),"only the working copy is monitored");
            var original=session;
            File.Move(paths[1],paths[1]+".tmp");
            await WaitUntil(()=>status.Contains("保存先"));
            test(original==session && Viewing && list.Rows.Total==0,"missing save target keeps last good display");
            File.Move(updated,paths[1]);
            await WaitUntil(()=>session!=original && !busy && scan==null);
            test(list.Rows.Total==1 && through==pages,"renamed replacement triggers one complete refresh");
            homeButton.PerformClick();
            test(!Viewing && !homeButton.Visible && sample.Visible && cards.All(c=>c.Visible),
                "back arrow returns to the file picker");
            test(watched.Count==0 && saveTimer==null && scan==null,"home stops monitoring and scanning");
            Sample();
            await WaitUntil(()=>!busy && scan==null);
            // Both sides must have a page for the save anchor to be exercised.
            string copy=paths[1]+".local.xlsx";
            using (var sampleData=Program.Resource("right.xlsx"))
            using (var output=File.Create(copy)) sampleData.CopyTo(output);
            AcceptFiles(new[]{copy},1);
            await WaitUntil(()=>!busy && scan==null);
            test(spread.Pair.Left!=null && spread.Pair.Right!=null && !edit[0].Enabled && edit[1].Enabled,
                "embedded sample can be compared to a local working copy");
            edit[1].PerformClick();
            saveTimer.Stop();
            var saved=watched.ToArray();
            var stale=Array.ConvertAll(saved,f=>f.Stamp());
            File.Copy(paths[1]+".tmp",paths[1],true);
            File.Replace(paths[1]+".tmp",copy,null);
            bool refreshed=false;
            try
            {
                original=session;
                // Simulate a newer save overtaking a read. The original result
                // must stay visible until the real timer observes a stable stamp.
                await ReloadComparison(saved,stale,true);
                test(original==session && status.Contains("完了を待って"),"discard a superseded save without publishing");
                string[] stamps=Array.ConvertAll(saved,f=>f.Stamp());
                await Task.Delay(saveTimer.Interval);
                await WaitUntil(()=>{
                    string[] next=Array.ConvertAll(saved,f=>f.Stamp());
                    bool stable=stamps.SequenceEqual(next);
                    stamps=next;
                    return stable && stamps[0]!=stale[0];
                });
                await ReloadComparison(saved,stamps,true);
                await WaitUntil(()=>!busy && scan==null);
                refreshed=original!=session;
            }
            catch (ArgumentException ex) { Console.WriteLine("Review trigger "+ex.GetType().Name); }
            if (!refreshed) Console.WriteLine("Review did not publish the stable replacement");
            test(refreshed,"refresh accepts an embedded sample on the opposite side");
            Home();
            AcceptFiles(new[]{paths[1],paths[1]},-1);
            await WaitUntil(()=>!busy && scan==null);
            SetZoom(SheetPercents.Length-1);
            spread.ScrollToPosition(new System.Drawing.Point(72,56),true);
            spread.Refresh();
            var pan=spread.ScrollOffset;
            ToggleRail();ToggleRail();spread.Refresh();
            test(pan==spread.ScrollOffset && pan.X>0,"opening and closing the list preserves a manually panned view");
            through=0;placeholder=false;search.Text="missing";
            RefreshRows(false);
            test(!list.EmptyMessage.Contains("ありません"),"pending filter results do not claim no match");
            scanFailed=true;
            RefreshRows(false);
            test(list.EmptyMessage.Contains("できません") || list.EmptyMessage.Contains("エラー"),"search failure takes priority over an empty filter");
            scanFailed=false;through=pages;
            RefreshRows(false);
            test(list.EmptyMessage.Contains("ありません"),"completed empty query is final");
            Home();
            AcceptFiles(new[]{paths[0]},0);
            test(!Viewing && !busy && files[1]==null,"local one-file drop waits for a second file");
            AcceptFiles(new[]{paths[1]},1);
            await WaitUntil(()=>!busy && scan==null);
            test(Viewing && edit.All(e=>e.Enabled) && list.Rows.Total==0,"two local files compare without SVN, both editable");
            Home();
        }
    }
}
