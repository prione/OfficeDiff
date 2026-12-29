using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeDiff
{
    static partial class Tests
    {
        static void TestViewport()
        {
            var files=new[]{EntryBook(false),EntryBook(true)};
            var word=new[]{Paragraphs("viewA",false),Paragraphs("viewB",true)};
            var slides=new[]{PageDocument("deckA",false,false,true),PageDocument("deckB",false,true,true)};
            var drawings=new[]{PageDocument("mapA",true,false,true),PageDocument("mapB",true,true,true)};
            Exception failure=null;
            using (var window=new MainWindow(files))
            {
                window.Shown+=async delegate {
                    try { await window.ExerciseViewport(word,slides,drawings,Check); }
                    catch (Exception ex) { failure=ex; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (failure!=null) throw failure;
        }
    }

    sealed partial class MainWindow
    {
        Task ViewReady() { return WaitUntil(()=>!busy && scan==null && !spread.LoadingRange); }

        internal async Task ExerciseViewport(string[] word,string[] slides,string[] drawings,Action<bool,string> check)
        {
            await ViewReady();
            check(spread.IsSheet && sheets.Text=="東京" && zoom.Text=="100%","Excel opens at readable scale");
            closePanel.PerformClick();
            ViewKey(Keys.Control|Keys.PageDown);
            await ViewReady();
            check(sheets.Text=="大阪" && !showRail && current==2,"Ctrl+PageDown while list hidden");
            panel.PerformClick();
            spread.Focus();
            number.Text="j24";PositionInput();
            await ViewReady();
            check(spread.FirstCell==new Point(9,23) && spread.LastCell.X>=12 && spread.LastCell.Y>=32 &&
                spread.CachedRanges>=3,"four ranges straddling column L and row 32");
            var start=spread.ScrollOffset;
            spread.WheelAt(Point.Empty,-120,Keys.None);
            spread.WheelAt(Point.Empty,-120,Keys.Shift);
            check(spread.ScrollOffset==new Point(start.X+spread.CellW,start.Y+3*spread.CellH),"both wheel axes");
            var old=spread.ScrollOffset;
            var pointer=new Point(D(48)+100,D(28)+80);
            double x=(old.X+100)/(double)spread.CellW,y=(old.Y+80)/(double)spread.CellH;
            spread.WheelAt(pointer,120,Keys.Control);
            check(zoom.Text=="110%" && Math.Abs(spread.ScrollOffset.X+100-x*spread.CellW)<=1 &&
                  Math.Abs(spread.ScrollOffset.Y+80-y*spread.CellH)<=1,"zoom keeps pointed cell under mouse");
            spread.WheelAt(new Point(spread.Width/2+pointer.X,pointer.Y),-120,Keys.Control);
            check(Math.Abs(spread.ScrollOffset.X-old.X)<=1 && Math.Abs(spread.ScrollOffset.Y-old.Y)<=1,
                "right pane zoom shares the same position");
            check(!spread.GoToCell("A0") && !spread.GoToCell("XFE1") && !spread.GoToCell("B12x"),"invalid cell addresses rejected");
            check(spread.GoToCell("$N$71"),"absolute A1 cell input");
            await ViewReady();
            check(current==7 && spread.FirstCell.X<=13 && spread.LastCell.X>=13 && spread.LastCell.Y>=70,
                "typed address loads correct range");
            spread.Focus();ViewKey(Keys.Control|Keys.Home);
            await ViewReady();
            check(current==2 && spread.ScrollOffset.IsEmpty,"Excel Ctrl+Home");
            ViewKey(Keys.Control|Keys.PageUp);
            await ViewReady();
            check(sheets.Text=="東京" && current==1 && spread.CachedRanges==0,"Ctrl+PageUp drops cached ranges");
            SwitchSheet(1);await ViewReady();
            check(current==2 && sheets.Text=="大阪","sheet menu selection");
            SwitchSheet(0);await ViewReady();
            Jump(list.Rows[0]);await ViewReady();
            check(current==7 && sheets.Text=="大阪" && spread.Selection!=null && spread.LastCell.Y>=70,
                "difference list changes sheets and reveals cell");
            for (int i=0;i<24;i++)
                spread.ScrollToPosition(new Point((i%2)*1200,(i*357)%2400),true);
            spread.GoToCell("A1");await ViewReady();
            check(current==2 && spread.CachedRanges<=4 && !scanFailed,"rapid scrolling cancels stale loads");

            AcceptFiles(word,-1);await ViewReady();
            check(!spread.IsSheet && session.Kind=="Word" && pages>=2,"multi-page Word document");
            int step=spread.PageStep;
            spread.ScrollToPosition(new Point(0,step-spread.Height/2-20),true);
            await ViewReady();
            check(spread.CachedRanges>=1 && current==1,"both Word pages visible around boundary");
            spread.WheelAt(Point.Empty,-120,Keys.None);
            await ViewReady();
            check(current==2 && number.Text=="2" && !busy,"continuous Word scroll promotes page 2");
            int before=spread.ScrollOffset.Y;
            spread.WheelAt(new Point(110,200),120,Keys.Control);
            await ViewReady();
            check(spread.Zoom>0 && spread.ScrollOffset.Y>0 && before>0,"Word zoom stays on the reading position");
            spread.PanKey(Keys.Control|Keys.Home);
            await ViewReady();
            check(current==1 && spread.ScrollOffset.IsEmpty,"Word scrolls back to start");

            foreach (var pair in new[]{slides,drawings})
            {
                AcceptFiles(pair,-1);
                await ViewReady();
                string kind=session.Kind;
                spread.WheelAt(Point.Empty,-120,Keys.None);await ViewReady();
                check(current==2 && pages>2,kind+" wheel changes fitted page");
                SetZoom(4);
                spread.ScrollToPosition(Point.Empty,true);
                spread.WheelAt(Point.Empty,-120,Keys.Shift);
                spread.WheelAt(Point.Empty,-120,Keys.None);
                check(current==2 && spread.ScrollOffset.X>0 && spread.ScrollOffset.Y>0,
                    kind+" zoomed page pans in both directions");
                SetZoom(0);spread.WheelAt(Point.Empty,120,Keys.None);
                await ViewReady();
                check(current==1 && spread.ScrollOffset.IsEmpty,kind+" returns to previous page at fit");
            }
            Home();
            check(!Viewing && spread.CachedRanges==0 && !spread.LoadingRange,"return to picker releases all views");
        }
    }
}
