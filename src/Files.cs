
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class MainWindow
    {
        bool swapPending;
        void Sample()
        {
            if (busy) return;
            files[0]="\0left.xlsx";files[1]="\0right.xlsx";
            titles[0]="売上計画_変更前.xlsx";titles[1]="売上計画_変更後.xlsx";
            LoadFiles();
        }
        void ReverseNames()
        {
            Array.Reverse(files);Array.Reverse(titles);
            if (Viewing) Text=FileLabel(0)+"  →  "+FileLabel(1);
        }
        void Swap()
        {
            if (busy) return;
            ReverseNames();
            if (!Viewing) { Arrange();return; }
            swapPending=true;
            swapped=!swapped;
            Navigate(current,reset:true);
        }
        void BindDrop(Control control,int side)
        {
            control.AllowDrop=true;
            control.DragEnter+=delegate(object sender,DragEventArgs e) {
                if (busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Effect=DragDropEffects.Copy;
                var b=control as ActionButton;
                if (b!=null) { b.Over=true;b.Invalidate(); }
            };
            control.DragLeave+=delegate {
                var b=control as ActionButton;
                if (b!=null) { b.Over=false;b.Invalidate(); }
            };
            control.DragDrop+=delegate(object sender,DragEventArgs e) {
                var b=control as ActionButton;
                if (b!=null) { b.Over=false;b.Invalidate(); }
                if (busy) return;
                int slot=side;
                if (side==-2) slot=spread.PointToClient(new Point(e.X,e.Y)).X<spread.Width/2 ? 0 : 1;
                AcceptFiles(e.Data.GetData(DataFormats.FileDrop) as string[],slot);
            };
        }
        void AcceptFiles(string[] selected,int slot)
        {
            if (selected==null || selected.Length<1 || busy) return;
            if (selected.Length>2) { MessageBox.Show(this,"ファイルを 2 つまで選択してください。","OfficeDiff");return; }
            if (selected.Length==1)
            {
                if (slot<0) slot=files[0]==null ? 0 : 1;
                files[slot]=selected[0];titles[slot]=null;
            }
            else
            {
                Array.Copy(selected,files,2);
                titles[0]=titles[1]=null;
            }
            if (files[0]!=null && files[1]!=null) LoadFiles();
            else Arrange();
        }
        string[] Choose(int side)
        {
            using (var dialog=new OpenFileDialog())
            {
                dialog.Title=side<0 ? "比較するファイルを選択" : side==0 ? "変更前のファイル" : "変更後のファイル";
                dialog.Filter="Office / Visio|*.docx;*.xlsx;*.pptx;*.docm;*.xlsm;*.pptm;*.doc;*.xls;*.ppt;*.vsd;*.vsdx;*.vsdm|すべてのファイル|*.*";
                dialog.RestoreDirectory=true;dialog.Multiselect=side<0;
                return dialog.ShowDialog(this)==DialogResult.OK ? dialog.FileNames : null;
            }
        }
        void Pick(int side) { if (!busy) AcceptFiles(Choose(side),side); }
        void ChoosePair()
        {
            if (busy) return;
            var first=Choose(-1);
            if (first==null) return;
            if (first.Length==1)
            {
                var second=Choose(1);
                if (second==null) return;
                first=new[]{first[0],second[0]};
            }
            AcceptFiles(first,-1);
        }
        void SetZoom(int index)
        {
            if (spread.IsSheet) { SetSheetZoom(index);return; }
            zoomIndex=Math.Min(factors.Length-1,Math.Max(index,0));
            zoom.Text=zoomNames[zoomIndex];
            smaller.Enabled=zoomIndex>0;larger.Enabled=zoomIndex+1<factors.Length;
            if (Viewing) spread.ZoomPages(factors[zoomIndex],spread.WheelAnchor);
            else spread.Zoom=factors[zoomIndex];
        }
        void MenuFor(Control button,string[] choices,int index,Action<int> apply)
        {
            var menu=new ContextMenuStrip { Font=Style.Face(13),ShowImageMargin=false,ShowCheckMargin=true,
                BackColor=Style.Paper,ForeColor=Style.Ink };
            for (int i=0;i<choices.Length;i++)
            {
                int n=i;
                var item=new ToolStripMenuItem(choices[i].Replace("&","&&")) { Checked=n==index };
                item.Click+=delegate { apply(n); };
                menu.Items.Add(item);
            }
            menu.Closed+=delegate {
                if (closed || !IsHandleCreated) { menu.Dispose();return; }
                BeginInvoke((Action)delegate {
                    menu.Dispose();
                    if (!closed && Viewing && button.Focused) spread.Focus();
                });
            };
            menu.Show(button,0,button.Height);
        }
        void ChooseZoom() { MenuFor(zoom,spread.IsSheet ? sheetZoomNames : zoomNames,zoomIndex,SetZoom); }
        void SwitchSheet(int index)
        {
            if (!busy && Viewing && session.Sheets!=null && !session.PendingRows &&
                index>=0 && index<session.SheetStarts.Length && index!=session.SheetIndex(current))
                Navigate(session.SheetStarts[index]);
        }
        void ChooseSheet()
        {
            if (busy || !Viewing || session.Sheets==null) return;
            MenuFor(sheets,session.Sheets,session.SheetIndex(current),SwitchSheet);
        }
        void Settings()
        {
            using (var dialog=new Form { Font=Style.Face(13),AutoScaleMode=AutoScaleMode.None,Text="OfficeDiff  4.6.6",
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,
                MinimizeBox=false,ShowInTaskbar=false,BackColor=Style.Paper,ForeColor=Style.Ink,ClientSize=new Size(D(594),D(286)) })
            {
                var title=new Label { Text="TortoiseSVN との連携",Font=Style.Face(19,true) };
                title.SetBounds(D(24),D(20),D(540),D(40));
                var note=new Label { Text="「設定」→「差分ビューアー」→「高度な設定」で、比較する拡張子ごとに\r\n次のコマンドを登録します。",ForeColor=Style.Muted };
                note.SetBounds(D(24),D(68),D(540),D(55));
                var line=new TextBox { Multiline=true,ReadOnly=true,BackColor=Style.Canvas,ForeColor=Style.Ink,
                    Text="\""+Application.ExecutablePath+"\" %base %mine %bname %yname",ScrollBars=ScrollBars.Vertical };
                line.SetBounds(D(25),D(125),D(544),D(73));
                var copy=new ActionButton { Text="コマンドをコピー",Glyph="copy",Tone=Tone.Solid };
                copy.SetBounds(D(397),D(221),D(172),D(40));
                copy.Click+=delegate {
                    try { Clipboard.SetText(line.Text);copy.Text="コピーしました"; }
                    catch (Exception) { line.Focus();line.SelectAll();copy.Text="Ctrl+C でコピー"; }
                };
                var license=new ActionButton { Text="ライセンス",Tone=Tone.Plain };
                license.SetBounds(D(17),D(221),D(102),D(40));
                license.Click+=delegate {
                    using (var reader=new StreamReader(Program.Resource("legacy.txt")))
                        MessageBox.Show(dialog,reader.ReadToEnd(),"b2xtranslator");
                };
                var close=new ActionButton { Text="閉じる",Tone=Tone.Outline,DialogResult=DialogResult.Cancel };
                close.SetBounds(D(282),D(221),D(100),D(40));
                dialog.Controls.AddRange(new Control[]{title,note,line,copy,close,license});
                dialog.CancelButton=close;
                dialog.ShowDialog(this);
            }
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key)
        {
            if (key==Keys.Escape && busy) { Cancel();return true; }
            if (key==(Keys.Control|Keys.O)) { ChoosePair();return true; }
            if (Viewing && !busy)
            {
                if (key==Keys.F5) { RefreshSaved(true);return true; }
                if (key==Keys.F3 || key==(Keys.Shift|Keys.F3)) { Step(key==Keys.F3 ? 1 : -1);return true; }
                if (ViewKey(key)) return true;
                if (key==(Keys.Control|Keys.F)) { if (!showRail) ToggleRail();search.Focus();search.SelectAll();return true; }
            }
            return base.ProcessCmdKey(ref msg,key);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !closed)
            {
                closed=true;
                if (startup!=null) { startup.Abandon();startup=null; }
                CloseSession();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
