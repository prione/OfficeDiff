using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        static List<Difference> Group(int page,int size)
        {
            return Enumerable.Range(0,size).Select(i=>new Difference {
                Page=page,Type=i%5,Left=i,Right=i+1,Location="表"+page+" ・ B"+i,
                Detail=i%2==0 ? "予算 → 実績" : "計画", Area=new RectangleF(1.5f,i,2,3)
            }).ToList();
        }

        static void TestDifferenceStore()
        {
            using (var rows=new DifferenceStore())
            {
                var chosen=Group(2,512);
                chosen[12].Structure=true;
                rows.Add(2,chosen);
                rows.Add(40,Group(40,512));
                for (int p=3;p<=32;p++) rows.Add(p,Group(p,512));
                rows.Add(1,Group(1,512));
                rows.Add(2,Group(2,512));
                var item=chosen[12];
                Check(rows.Total==33*512 && rows.Cached<=4096,"bounded result cache, out-of-order and duplicate pages");
                var loaded=rows[512+12];
                Check(loaded!=item && loaded.SameTarget(item) && loaded.Location==item.Location &&
                    loaded.Detail==item.Detail && loaded.Area==item.Area && rows.IndexOf(item)==524,
                    "reload a spilled jump target with its text, type and bounds");
                rows.Filter("表の構造");
                Check(rows.Count==1 && rows[0].SameTarget(item) && rows[0].Structure,"structural label survives spill, filter and reload");
                rows.Filter("実績");
                rows.Add(33,Group(33,512));
                Check(rows.Count==34*256 && rows.IndexOf(item)==262 && rows[262].SameTarget(item) &&
                    rows.IndexOf(chosen[13])<0 && rows[rows.Count-1].Page==40,"filtered results include new pages");
                rows.Filter("表2 ・ B12");
                Check(rows.Count==11 && rows[0].SameTarget(item) && rows[10].Left==129,
                    "filtered index skips pages with no matches");
                Check(rows.Adjacent(40,-1).Page==33 && rows.Adjacent(33,1).Page==40 &&
                    rows.Adjacent(1,-1)==null && rows.Adjacent(40,1)==null,"F3 ignores filter and skips gaps");
                rows.Filter("");
                Check(rows.Count==rows.Total && rows.Cached<=4096,"clearing a filter does not load the entire store");
                rows.Clear();
                Check(rows.Total==0 && rows.Count==0 && rows.Cached==0,"comparison reset releases result cache");
            }
        }

        static void CheckScanEntries(RenderSession session,int page,bool ignore)
        {
            var found=session.ScanEntries(page,ignore,None).GetAwaiter().GetResult();
            using (var pair=session.Read(page,ignore,None).GetAwaiter().GetResult())
            {
                var drawn=session.Entries(page,pair);
                Check(found.Count==drawn.Count && found.Zip(drawn,(a,b)=>a.SameTarget(b) && a.Location==b.Location &&
                    a.Detail==b.Detail && a.Area==b.Area).All(same=>same),"background results agree with visible marks on page "+page);
            }
        }

        static string ManyChanges(int revision)
        {
            var xml=new StringBuilder("<worksheet><dimension ref='A1:L640'/><sheetData>");
            for (int r=1;r<=640;r++)
            {
                xml.Append("<row r='").Append(r).Append("'>");
                for (char c='A';c<='L';c++)
                    xml.Append("<c r='").Append(c).Append(r).Append("'><v>").Append(r+revision).Append("</v></c>");
                xml.Append("</row>");
            }
            xml.Append("</sheetData></worksheet>");
            return Create("scan"+revision+".xlsx",z=>{
                Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='表' r:id='a'/></sheets></workbook>");
                Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/a.xml","a")+"</Relationships>");
                Add(z,"xl/worksheets/a.xml",xml.ToString());
            });
        }

        static void TestBackground()
        {
            var files=new[]{ManyChanges(0),ManyChanges(1)};
            var other=new[]{EntryBook(false),EntryBook(true)};
            Exception failure=null;
            using (var window=new MainWindow(files))
            {
                window.Shown+=async delegate {
                    try { await window.CheckBackground(files,other,Check); }
                    catch (Exception ex) { failure=ex; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (failure!=null) throw failure;
        }
    }

    // Compiled into Tests.exe only. Exercise the same UI handlers as the EXE.
    sealed partial class MainWindow
    {
        async Task WaitUntil(Func<bool> ready)
        {
            var watch=Stopwatch.StartNew();
            while (!ready())
            {
                if (scanFailed || watch.ElapsedMilliseconds>60000)
                    throw new Exception("Scan failed or timed out: "+status+" "+scanStatus);
                await Task.Delay(10);
            }
        }

        internal async Task CheckBackground(string[] pair,string[] other,Action<bool,string> check)
        {
            await WaitUntil(()=>!busy && through>=2);
            var original=scan;
            closePanel.PerformClick();
            check(!showRail && original!=null && scan==original && !Controls.ContainsKey("pause"),
                "closing the panel keeps the current search running without pause controls");
            panel.PerformClick();panel.PerformClick();
            check(!showRail && scan==original,"toggling the panel never starts a second search");
            await WaitUntil(()=>scan==null);
            check(through==pages && pages==20 && list.Rows.Total==7680 && list.Rows.Cached<=4096,
                "hidden search finishes beyond 2000 changes with a bounded result cache");
            panel.PerformClick();
            check(showRail && scan==null && list.Rows.Count==7680,"reopening shows completed results immediately");
            search.Focus();
            search.Text="A3";
            search.Text="L640";
            await WaitUntil(()=>filterJob==null);
            check(list.Rows.Count==1 && list.Rows[0].Page==20,"latest async query wins and includes spilled rows");
            search.Text="";
            await WaitUntil(()=>filterJob==null);
            check(list.Rows.Count==7680,"clearing async filter restores all jumps");
            Jump(list.Rows[384]);
            await WaitUntil(()=>!busy);
            check(current==2 && list.Rows.IndexOf(list.Selection)==384,"jump to an evicted page");
            forward.PerformClick();
            check(list.Rows.IndexOf(list.Selection)==385,"F3 continues from a reloaded selection");
            closePanel.PerformClick();
            AcceptFiles(pair,-1);
            await WaitUntil(()=>!busy);
            check(!showRail && scan!=null,"opening another document starts the search while hidden");
            await WaitUntil(()=>through>=2);
            AcceptFiles(other,-1);
            await WaitUntil(()=>!busy && scan==null);
            check(!showRail && through==7 && list.Rows.Total==3,"switching comparisons cancels the old search");
            forward.PerformClick();
            await WaitUntil(()=>!busy);
            panel.PerformClick();
            check(showRail && current==7 && list.Rows.IndexOf(list.Selection)==0,"hidden F3 and reopen preserve the jump");
            Home();
            check(scan==null && list.Rows.Total==0 && !Viewing,"returning home clears background results");
        }
    }
}
