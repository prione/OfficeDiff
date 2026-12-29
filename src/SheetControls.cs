using System;
using System.Drawing;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class MainWindow
    {
        internal static readonly int[] SheetPercents={50,60,70,80,90,100,110,125,150,175,200,250,300};
        readonly string[] sheetZoomNames=Array.ConvertAll(SheetPercents,n=>n+"%");
        readonly ActionButton smaller,larger;
        string PositionText { get { return spread.IsSheet ? spread.Address(spread.AddressTarget??spread.FirstCell) : current.ToString(); } }
        void UpdatePosition()
        {
            if (!spread.IsSheet || closed) return;
            if (!number.Focused) number.Text=PositionText;
            Invalidate(new Rectangle(0,bodyBottom,railX,D(NavigationHeight)));
        }
        void SetSheetZoom(int index)
        {
            zoomIndex=Math.Max(0,Math.Min(SheetPercents.Length-1,index));
            zoom.Text=sheetZoomNames[zoomIndex];
            smaller.Enabled=zoomIndex>0;larger.Enabled=zoomIndex+1<SheetPercents.Length;
            float factor=SheetPercents[zoomIndex]/100f;
            if (spread.IsSheet) spread.ZoomSheet(factor,spread.WheelAnchor);
            else spread.Zoom=factor;
        }
        void AttachView(int n,Point? offset)
        {
            if (session.Sheets==null)
            {
                spread.BindPages(session,n,spaces.Active,offset);
                return;
            }
            sheets.Text=session.Sheets[session.SheetIndex(n)];
            spread.BindGrid(session,n,spaces.Active,offset);
        }
        void OnScrollRange(int n)
        {
            current=n;
            currentRows=list.Rows.InMemory(n)??session.Entries(n,spread.Pair);
            if (!spread.IsSheet)
            {
                if (!number.Focused) number.Text=n.ToString();
                previous.Enabled=current>1;next.Enabled=current<pages;
                status=spread.Pair.Changed ? "このページに差分があります" : "このページに差分はありません";
                Invalidate();
            }
            list.Selection=null;
            if (showRail) list.Invalidate();
        }
        void PositionInput()
        {
            string address=number.Text;
            spread.Focus();
            if (spread.IsSheet)
            {
                if (!spread.GoToCell(address))
                {
                    status=session.PendingRows ? "範囲を確認中です。完了後に再入力してください" : "範囲内のセル番地を入力してください（例 N71）";
                    Invalidate();
                }
                else { list.Selection=null;spread.Selection=null;list.Invalidate();status=GridHint;Invalidate(); }
            }
            else
            {
                int n;
                if (Int32.TryParse(address,out n)) Navigate(n);
            }
            number.Text=PositionText;
        }
        const string GridHint="Shift + ホイールで横移動　　Ctrl + ホイールで拡大縮小";
        void ZoomBy(int delta)
        {
            int index=zoomIndex+delta;
            if (!spread.IsSheet && spread.WidthAlreadyFits)
            {
                if (index==1) index+=delta;
                if (zoomIndex==1 && delta<0) return;
            }
            SetZoom(index);
        }
        void Turn(int delta)
        {
            if (!busy && Viewing && current+delta>=1 && current+delta<=pages) Navigate(current+delta);
        }
        bool ViewKey(Keys key)
        {
            if (key==(Keys.Control|Keys.G)) { number.Focus();number.SelectAll();return true; }
            if (key==(Keys.Control|Keys.Oemplus) || key==(Keys.Control|Keys.Add)) { ZoomBy(1);return true; }
            if (key==(Keys.Control|Keys.OemMinus) || key==(Keys.Control|Keys.Subtract)) { ZoomBy(-1);return true; }
            if (key==(Keys.Control|Keys.D0)) { SetZoom(spread.IsSheet ? Array.IndexOf(SheetPercents,100) : 0);return true; }
            if (!spread.IsSheet && (key==Keys.PageDown || key==Keys.PageUp))
            {
                Turn(key==Keys.PageDown ? 1 : -1);return true;
            }
            if (spread.IsSheet && (key==(Keys.Control|Keys.PageDown) || key==(Keys.Control|Keys.PageUp)))
            {
                if (indexJob!=null || session.PendingRows) return true;
                int index=session.SheetIndex(current)+((key&Keys.KeyCode)==Keys.PageDown ? 1 : -1);
                SwitchSheet(index);
                return true;
            }
            if (search.Focused || number.Focused || list.Focused) return false;
            return spread.PanKey(key);
        }
    }
}
