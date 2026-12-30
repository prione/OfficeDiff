using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    // Hold the single reader without slowing down production code. The gate
    // makes the race reproducible even on hosts with fast local storage.
    sealed partial class RenderSession
    {
        internal int QueueDepth { get { return queue.Count; } }
        internal Task<bool> HoldReader(ManualResetEventSlim entered,ManualResetEventSlim release)
        {
            return Submit(()=>{ entered.Set(); return release.Wait(30000); });
        }
    }

    sealed partial class Spread
    {
        internal PagePair Peek(int n) { return VisiblePair(n); }
    }

    static partial class Tests
    {
        static void TestConcurrency()
        {
            var excel=new[]{EntryBook(false),EntryBook(true)};
            var heavy=new[]{ManyChanges(0),ManyChanges(1)};
            var word=new[]{Paragraphs("multiA",false),Paragraphs("multiB",true)};
            int failures=0;
            Action<bool,string> test=(ok,label)=>{
                if (ok) Check(true,label);
                else { failures++;Console.WriteLine("FAIL "+label); }
            };
            using (var s=new RenderSession())
            using (var entered=new ManualResetEventSlim())
            using (var release=new ManualResetEventSlim())
            {
                s.Start(excel,None).GetAwaiter().GetResult();
                var gate=s.HoldReader(entered,release);
                if (!entered.Wait(15000)) throw new TimeoutException("reader");
                var pending=s.Display(7,true,None);
                s.Swapped=true;
                release.Set();
                test(gate.Result,"worker gate released");
                using (var pair=pending.Result)
                    test(s.Entries(7,pair).Any(d=>d.Detail=="777 → 778"),"queued display keeps its original direction");
                // A consumer may keep the completed Task even after disposing
                // its result. Neither page nor the diff graph may stay attached.
                var released=pending.Result;
                released.Dispose();
                test(released.Left==null && released.Right==null && released.Before==null &&
                     released.After==null && released.FlowEdits==null,
                     "completed display task releases both frames and marks on repeated disposal");
                using (var pair=s.DisplayRange(7,true,1,None).Result)
                    test(s.Entries(7,pair).Any(d=>d.Detail=="778 → 777"),"next read sees new direction");
            }
            foreach (bool swap in new[]{false,true})
            using (var s=new RenderSession { Swapped=swap })
            {
                s.Start(excel,None).GetAwaiter().GetResult();
                var hit=s.FindSheetEntries(0,true,None,null).Result;
                using (var pair=s.Read(7,true,None).Result)
                {
                    var expected=s.Entries(7,pair);
                    test(hit.Page==7 && hit.Rows!=null && hit.Rows.Count==expected.Count &&
                        hit.Rows.Zip(expected,(l,r)=>l.SameTarget(r) && l.Detail==r.Detail &&
                        l.Area==r.Area && l.Location==r.Location).All(equal=>equal),
                        "one pass returns all cell descriptors, swapped="+swap);
                }
            }
            Exception failure=null;
            using (var window=new MainWindow(heavy))
            {
                window.Shown+=async delegate {
                    try { await window.StressActions(excel,heavy,word,test); }
                    catch (Exception ex) { failure=ex; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (failure!=null) throw failure;
            if (failures>0) throw new Exception(failures+" failed concurrency checks");
        }
    }

    sealed partial class MainWindow
    {
        internal async Task StressActions(string[] excel,string[] heavy,string[] word,Action<bool,string> test)
        {
            await ViewReady();
            test(list.Rows.Total==7680 && spread.Pair.Left.Page==null,"plain initial sheet skips raster allocation");
            using (var entered=new ManualResetEventSlim())
            using (var release=new ManualResetEventSlim())
            {
                var gate=session.HoldReader(entered,release);
                try
                {
                    await WaitUntil(()=>entered.IsSet);
                    for (int i=0;i<120;i++)
                        spread.GoToCell("B"+(i%2==0 ? "130" : "585"));
                    spread.GoToCell("A520");
                    Console.WriteLine("Queued scroll requests: "+session.QueueDepth);
                    test(session.QueueDepth==1,"121 rapid scrolls leave only one queued request");
                }
                finally { release.Set(); }
                if (!await gate) throw new TimeoutException("blocked UI");
                await ViewReady();
                test(current==17 && spread.FirstCell.Y==519 && !scanFailed,"last scroll wins after cancellation");
            }
            var original=spread.ScrollOffset;
            Swap();await ViewReady();
            test(spread.ScrollOffset==original && list.Rows.Total==7680 && list.Rows[0].Detail=="2 → 1",
                "swap during comparison refresh preserves position and reverses descriptors");
            search.Focus();search.Text="L640";
            test(filterJob!=null,"large filter runs asynchronously");
            AcceptFiles(excel,-1);await ViewReady();
            test(!swapped && filterJob==null && list.Rows.Total==3 && list.Rows.Count==3 && through==pages,
                "old asynchronous filter cannot publish into replacement");
            ViewKey(Keys.Control|Keys.PageDown);await ViewReady();
            spread.GoToCell("J24");await ViewReady();
            var target=spread.Peek(5);
            Navigate(5);await ViewReady();
            test(target!=null && Object.ReferenceEquals(target,spread.Pair),"jump takes ownership of already displayed Excel range");
            ChangeSpaces();await ViewReady();
            test(list.Rows.Total==4 && !spaces.Active,"strict whitespace refresh invalidates prior results");
            ChangeSpaces();await ViewReady();
            test(list.Rows.Total==3 && spaces.Active,"ignore whitespace restores original results");
            spaces.PerformClick();await ViewReady();
            test(!spaces.Active && list.Rows.Total==4,"comparison toolbar still supports strict whitespace");
            Home();
            test(!spaces.Visible && open.Visible && Math.Abs(open.Left+open.Width/2-ClientSize.Width/2)<=1,
                "picker hides whitespace and centers the file button");
            AcceptFiles(new[]{excel[0]},0);
            test(!spaces.Visible && !Viewing,"single-file selection does not show comparison options");
            AcceptFiles(new[]{excel[1]},1);await ViewReady();
            test(spaces.Visible && spaces.Active && list.Rows.Total==3,
                "new comparison starts with whitespace ignored after a strict comparison");
            await RapidModes(test);
            AcceptFiles(word,-1);await ViewReady();
            spread.ScrollToPosition(new Point(0,spread.PageStep-spread.Height/2-30),true);
            await ViewReady();
            var second=spread.Peek(2);
            ViewKey(Keys.PageDown);await ViewReady();
            test(second!=null && current==2 && Object.ReferenceEquals(second,spread.Pair),
                "page turn reuses visible Word page");
            for (int i=0;i<3;i++)
            {
                AcceptFiles(heavy,-1);
                await WaitUntil(()=>!busy && through>=2);
                spread.GoToCell("A628");
                Home();
                AcceptFiles(excel,-1);await ViewReady();
                test(through==7 && pages==7 && list.Rows.Total==3 && current==1 && !spread.LoadingRange &&
                    sheets.Text=="東京" && !scanFailed,"close during scan and scroll then reopen "+(i+1));
            }
            Home();
        }
    }
}
