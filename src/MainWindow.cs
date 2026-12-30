
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OfficeDiff
{
    sealed partial class MainWindow : Form
    {
        readonly ToolTip tips=new ToolTip();
        readonly ActionButton homeButton,sample,svn,theme,open,swap,spaces,mask,zoom,panel,closePanel,
            previous,next,back,forward,sheets,cancel;
        readonly ActionButton[] cards=new ActionButton[2],names=new ActionButton[2],edit=new ActionButton[2];
        readonly TextBox number=new TextBox(),search=new TextBox();
        readonly ChangeList list=new ChangeList();
        readonly Spread spread=new Spread();
        readonly string[] files=new string[2],titles=new string[2];
        readonly string[] zoomNames={"全体を表示","幅に合わせる","幅の 125%","幅の 150%","幅の 200%","幅の 300%","幅の 400%"};
        readonly float[] factors={0,1,1.25f,1.5f,2,3,4};
        bool showRail=true,busy,placeholder,closed;
        int zoomIndex,railX,bodyBottom,navX;
        string status="",elapsed="",scanStatus="";
        bool Viewing { get { return spread.Pair!=null; } }
        static int D(int n) { return Style.D(n); }
        const int ToolbarHeight=48, FileRowHeight=42, DocumentTop=ToolbarHeight+FileRowHeight;
        const int SearchHeight=32, ListTop=DocumentTop+SearchHeight+12;
        const int NavigationHeight=50, StatusHeight=37, ScanTop=StatusHeight+45;
        int NavigationTop { get { return bodyBottom+D((NavigationHeight-36)/2); } }

        ActionButton ButtonFor(string name,string text,Tone tone,string glyph,Action action,string hint="")
        {
            var button=new ActionButton { Name=name,Text=text,Tone=tone,Glyph=glyph,
                AccessibleName=hint.Length>0 ? hint : text,Font=Style.Face(13) };
            button.Click+=delegate { action(); };
            Controls.Add(button);
            if (hint.Length>0) tips.SetToolTip(button,hint);
            return button;
        }

        public MainWindow(string[] args,Launch launch=null)
        {
            startup=launch;
            SuspendLayout();
            AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
            Font=Style.Face(13);
            StartPosition=FormStartPosition.CenterScreen;
            Text="OfficeDiff";
            ShowIcon=false;
            if (Environment.OSVersion.Platform==PlatformID.Win32NT)
                Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var work=Screen.PrimaryScreen.WorkingArea;
            MinimumSize=new Size(Math.Min(work.Width,D(902)),Math.Min(work.Height,D(578)));
            ClientSize=new Size(Math.Min(work.Width-D(40),D(1320)),Math.Min(work.Height-D(85),D(820)));
            homeButton=ButtonFor("home","",Tone.Plain,"return",Home,"ファイル選択に戻る");
            sample=ButtonFor("sample","サンプルで試す",Tone.Plain,"sample",Sample);
            svn=ButtonFor("svn","SVN 設定",Tone.Plain,"svn",Settings,"SVN 設定");
            theme=ButtonFor("theme","",Tone.Plain,"moon",SwitchTheme,"外観を切り替え");
            open=ButtonFor("open","開く",Tone.Solid,"open",ChoosePair,"ファイルを開く  Ctrl+O");
            spaces=ButtonFor("spaces","空白を無視",Tone.Check,null,ChangeSpaces);
            spaces.Active=true;
            mask=ButtonFor("mask","強調表示",Tone.Toggle,"eye",ToggleMarks,"強調表示");
            mask.Active=true;
            zoom=ButtonFor("zoom",zoomNames[0],Tone.Menu,"",ChooseZoom);
            smaller=ButtonFor("smaller","",Tone.Plain,"minus",()=>ZoomBy(-1),"縮小  Ctrl+−");
            larger=ButtonFor("larger","",Tone.Plain,"plus",()=>ZoomBy(1),"拡大  Ctrl++");
            panel=ButtonFor("panel","差分一覧",Tone.Toggle,"panel",ToggleRail,"差分一覧");
            closePanel=ButtonFor("closePanel","",Tone.Plain,"close",ToggleRail,"一覧を閉じる");
            cancel=ButtonFor("cancel","中止  Esc",Tone.Outline,"close",Cancel,"処理を中止");
            swap=ButtonFor("swap","",Tone.Outline,"swap",Swap,"左右を入れ替え");
            for (int i=0;i<2;i++)
            {
                int side=i;
                cards[i]=ButtonFor("card"+i,"",Tone.Card,null,()=>Pick(side),i==0 ? "変更前を選択" : "変更後を選択");
                names[i]=ButtonFor("side"+i,"",Tone.Name,null,()=>Pick(side),"クリックしてファイルを変更");
                edit[i]=ButtonFor("edit"+i,"編集",Tone.Plain,"pencil",()=>EditFile(side),
                    (i==0 ? "変更前" : "変更後")+"を Office で編集");
                cards[i].Side=names[i].Side=i;
                BindDrop(cards[i],side);BindDrop(names[i],side);
            }
            sheets=ButtonFor("sheets","",Tone.Menu,null,ChooseSheet,"シートを選択");
            previous=ButtonFor("previous","",Tone.Plain,"left",()=>Navigate(current-1),"前のページ  Page Up");
            next=ButtonFor("next","",Tone.Plain,"right",()=>Navigate(current+1),"次のページ  Page Down");
            back=ButtonFor("back","前の差分",Tone.Outline,"prev",()=>Step(-1),"前の差分  Shift+F3");
            forward=ButtonFor("forward","次の差分",Tone.Solid,"next",()=>Step(1),"次の差分  F3");
            number.Name="number";number.AccessibleName="表示位置";number.TextAlign=HorizontalAlignment.Center;
            number.BorderStyle=search.BorderStyle=BorderStyle.None;
            number.Enter+=delegate { number.SelectAll(); };
            number.Leave+=delegate { number.Text=PositionText; };
            number.KeyDown+=delegate(object sender,KeyEventArgs e) {
                if (e.KeyCode!=Keys.Enter) return;
                PositionInput();e.SuppressKeyPress=true;
            };
            search.Name="search";search.AccessibleName="差分の絞り込み";
            search.GotFocus+=delegate { if (placeholder) { placeholder=false;search.Text="";search.ForeColor=Style.Ink; } };
            search.LostFocus+=delegate { Hint(); };
            search.TextChanged+=delegate { if (!placeholder) ChangeFilter(); };
            search.KeyDown+=delegate(object sender,KeyEventArgs e) {
                if (e.KeyCode==Keys.Enter)
                {
                    if (filterJob!=null) selectFirst=true;
                    else if (list.Rows.Count>0) Jump(list.Rows[0]);
                    e.SuppressKeyPress=true;
                }
                if (e.KeyCode==Keys.Escape) { search.Text="";spread.Focus();e.SuppressKeyPress=true; }
            };
            spread.Name="pages";list.Name="changes";
            Controls.AddRange(new Control[]{spread,list,search,number});
            swap.BringToFront();
            spread.ZoomStep+=ZoomBy;
            spread.TurnPage+=Turn;
            spread.PositionChanged+=UpdatePosition;
            spread.RangeChanged+=OnScrollRange;
            spread.RangeError+=message=>{ status="表示できない範囲があります　"+message;Invalidate(); };
            list.Jump+=Jump;
            BindDrop(this,-1);BindDrop(spread,-2);
            ApplyTheme();
            Resize+=delegate { Arrange(); };
            ResumeLayout(false);
            if (args.Length>0) files[0]=args[0];
            if (args.Length>=2) files[1]=args[1];
            for (int i=0;i<2;i++)
                if (args.Length>i+2 && !String.IsNullOrWhiteSpace(args[i+2])) titles[i]=args[i+2];
            // The standard TortoiseSVN command supplies the revision and working-copy labels.
            // A revision label is arbitrary text, including a leading "--".
            if (args.Length>=3) baseRevision=files[0];
            Activated+=delegate { if (Viewing && !busy) RefreshEditAccess(); };
            Arrange();
            Shown+=delegate { if (files[0]!=null && files[1]!=null) LoadFiles(); else open.Focus(); };
        }

        void Hint()
        {
            if (search.Focused || (!placeholder && search.Text!="")) return;
            placeholder=true;
            search.ForeColor=Style.Muted;
            search.Text=session!=null && session.Kind=="Excel" ? "シート名・番地・内容で検索" : "位置・内容で検索";
        }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int size);
        void SwitchTheme() { Style.Dark=!Style.Dark; ApplyTheme(); }
        void ApplyTheme()
        {
            theme.Glyph=Style.Dark ? "sun" : "moon";
            BackColor=Style.Paper;
            search.BackColor=Style.Canvas; number.BackColor=Style.Paper;
            search.ForeColor=placeholder ? Style.Muted : Style.Ink; number.ForeColor=Style.Ink;
            if (IsHandleCreated && Environment.OSVersion.Platform==PlatformID.Win32NT)
            {
                int dark=Style.Dark ? 1 : 0;
                DwmSetWindowAttribute(Handle,20,ref dark,4);
            }
            Invalidate(true);
        }
        string FileLabel(int i) { return titles[i]??(files[i]==null ? "" : Path.GetFileName(files[i])); }
        void Arrange()
        {
            if (closed) return;
            bool view=Viewing,rail=view && showRail;
            bool home=!view && !busy && startup==null;
            int w=ClientSize.Width,h=ClientSize.Height;
            bool compact=w<D(1100);
            railX=rail ? w-Math.Max(D(245),Math.Min(D(320),w*21/100)) : w;
            bool narrowFiles=railX<D(780);
            int center=w/2;
            SuspendLayout();
            int toolY=D(7),toolH=D(34);
            homeButton.Visible=view;
            theme.SetBounds(w-D(44),toolY,D(34),toolH);
            int svnWidth=view && compact ? D(34) : D(104);
            svn.Text=view && compact ? "" : "SVN 設定";
            svn.SetBounds(theme.Left-D(4)-svnWidth,toolY,svnWidth,toolH);
            sample.SetBounds(D(10),toolY,D(153),toolH);
            sample.Visible=home;
            open.Visible=spaces.Visible=view || home;
            for (int i=0;i<2;i++)
            {
                cards[i].Text=names[i].Text=FileLabel(i);
                cards[i].Visible=home;names[i].Visible=view;
                edit[i].Visible=view;
                if (view)
                {
                    tips.SetToolTip(names[i],names[i].Text+"   ·   クリックして変更");
                    bool writable=editable[i];
                    edit[i].Glyph=writable ? "pencil" : "lock";
                    edit[i].Text=narrowFiles ? "" : writable ? "編集" : "閲覧";
                    edit[i].Enabled=writable && !busy;
                    edit[i].AccessibleName=(i==0 ? "変更前" : "変更後")+(writable ? "を Office で編集" : "は読み取り専用");
                    tips.SetToolTip(edit[i],edit[i].AccessibleName);
                }
            }
            foreach (var b in new Control[]{spread,zoom,panel,mask,back,forward,number}) b.Visible=view;
            bool grid=view && spread.IsSheet;
            previous.Visible=next.Visible=view && !grid;
            bool zoomButtons=view && w>=D(grid ? 745 : 830);
            smaller.Visible=larger.Visible=zoomButtons;
            number.AccessibleName=grid ? "セルへ移動  Ctrl+G" : "表示位置";
            tips.SetToolTip(number,grid ? "セル番地を入力して Enter  Ctrl+G" : "ページ番号を入力して Enter");
            closePanel.Visible=search.Visible=list.Visible=rail;
            sheets.Visible=view && session!=null && session.Sheets!=null && !session.PendingRows;
            swap.Visible=view || (home && (files[0]!=null || files[1]!=null));
            panel.Active=showRail;
            open.OnCanvas=spaces.OnCanvas=swap.OnCanvas=cancel.OnCanvas=!view;
            cancel.Visible=busy;
            cancel.SetBounds(w-D(132),h-D(34),D(117),D(29));
            if (view)
            {
                bodyBottom=h-D(NavigationHeight+StatusHeight);
                open.Text="開く";
                homeButton.SetBounds(D(8),toolY,D(34),toolH);
                open.SetBounds(D(48),toolY,D(80),toolH);
                spaces.SetBounds(D(152),toolY,D(106),toolH);
                bool narrowTools=w<D(765);
                int toggleWidth=D(narrowTools ? 34 : 106);
                mask.Text=narrowTools ? "" : "強調表示";
                panel.Text=narrowTools ? "" : "差分一覧";
                mask.SetBounds(D(266),toolY,toggleWidth,toolH);
                panel.SetBounds(svn.Left-D(20)-toggleWidth,toolY,toggleWidth,toolH);
                if (zoomButtons)
                {
                    larger.SetBounds(panel.Left-D(42),toolY,D(34),toolH);
                    int zw=D(grid ? 86 : 137);
                    zoom.SetBounds(larger.Left-zw-D(2),toolY,zw,toolH);
                    smaller.SetBounds(zoom.Left-D(36),toolY,D(34),toolH);
                }
                else zoom.SetBounds(panel.Left-D(147),toolY,D(137),toolH);
                int half=railX/2;
                int ew=D(narrowFiles ? 32 : 68),mid=D(ToolbarHeight+FileRowHeight/2);
                edit[0].SetBounds(half-D(23)-ew,mid-D(16),ew,D(32));
                edit[1].SetBounds(railX-D(8)-ew,mid-D(16),ew,D(32));
                names[0].SetBounds(0,D(ToolbarHeight),edit[0].Left,D(FileRowHeight)-1);
                names[1].SetBounds(half,D(ToolbarHeight),edit[1].Left-half,D(FileRowHeight)-1);
                swap.SetBounds(half-D(15),mid-D(15),D(30),D(30));
                spread.SetBounds(0,D(DocumentTop),railX,bodyBottom-D(DocumentTop));
                if (rail)
                {
                    int rw=w-railX;
                    closePanel.SetBounds(w-D(42),mid-D(16),D(32),D(32));
                    search.SetBounds(railX+D(42),D(DocumentTop+SearchHeight/2)-search.PreferredHeight/2,rw-D(62),search.PreferredHeight);
                    list.SetBounds(railX+1,D(ListTop),rw-1,h-D(ScanTop)-D(ListTop));
                    Hint();
                }
                int nav=NavigationTop;
                bool shortNav=railX<D(600);
                sheets.SetBounds(D(14),nav,D(railX<D(440) ? 44 : compact ? 104 : 148),D(36));
                navX=session!=null && session.Sheets!=null ? sheets.Right+D(8) : D(12);
                previous.SetBounds(navX,nav,D(31),D(36));
                number.SetBounds(navX+D(grid ? 74 : 43),nav+D(18)-number.PreferredHeight/2,D(grid ? 96 : 55),number.PreferredHeight);
                next.SetBounds(navX+D(182),nav,D(30),D(36));
                forward.Text=shortNav ? "" : "次の差分";
                back.Text=shortNav ? "" : "前の差分";
                forward.SetBounds(railX-D(shortNav ? 46 : 129),nav,D(shortNav ? 36 : 115),D(36));
                back.SetBounds(railX-D(shortNav ? 88 : 251),nav,D(shortNav ? 36 : 112),D(36));
            }
            else
            {
                int gap=D(30),cw=Math.Min(D(390),center-D(60));
                int ch=Math.Min(D(269),Math.Max(D(208),h-D(363)));
                int y=(h-ch)/2+D(4);
                for (int i=0;i<2;i++) cards[i].SetBounds(i==0 ? center-cw-gap/2 : center+gap/2,y,cw,ch);
                swap.SetBounds(center-D(20),y+ch/2-D(20),D(40),D(40));
                open.Text="2ファイルを選択";
                open.SetBounds(cards[1].Right-D(181),y+ch+D(15),D(177),D(44));
                spaces.SetBounds(cards[0].Left+D(3),y+ch+D(18),D(125),D(38));
            }
            foreach (var control in new Control[]{homeButton,open,swap,spaces,back,forward,number,sheets,sample,cards[0],cards[1],names[0],names[1]})
                control.Enabled=!busy;
            previous.Enabled=!busy && current>1;
            next.Enabled=!busy && (current<pages || (view && session.PendingRows));
            ResumeLayout(false);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            Style.Quality(g);
            int w=ClientSize.Width,h=ClientSize.Height;
            // A scan progress tick invalidates only its own footer. Avoid
            // measuring text throughout the rest of the window on every tick.
            if (Viewing && e.ClipRectangle.Top>=h-D(showRail ? ScanTop : StatusHeight))
            {
                if (showRail && e.ClipRectangle.Left>=railX && e.ClipRectangle.Bottom<=h-D(StatusHeight))
                {
                    PaintRailStatus(g,w,h);
                    return;
                }
                if (!showRail)
                {
                    PaintStatus(g,w,h);
                    return;
                }
            }
            Style.Rule(g,0,D(ToolbarHeight)-1,w,D(ToolbarHeight)-1);
            if (!Viewing)
            {
                var area=new Rectangle(0,D(ToolbarHeight),w,h-D(ToolbarHeight));
                using (var bg=new SolidBrush(Style.Canvas)) g.FillRectangle(bg,area);
                if (busy || startup!=null)
                {
                    Style.TextAt(g,busy ? status : "文書を比較しています…",area,Style.Accent,15,true,1);
                    return;
                }
                using (var dot=new SolidBrush(Color.FromArgb(42,Style.Muted)))
                    for (int y=D(75);y<h-D(49);y+=D(21))
                        for (int x=D(12);x<w;x+=D(21)) g.FillEllipse(dot,x,y,D(1),D(1));
                int top=cards[0].Top;
                string[] types={"Excel","Word","PowerPoint","Visio"};
                int[] brands={0x119876,0x3175d5,0xd66240,0x805dce};
                int at=w/2-D(191);
                for (int i=0;i<4;i++)
                {
                    var icon=new Rectangle(at,top-D(54),D(19),D(22));
                    Style.Box(g,icon,4,Style.C(brands[i]));
                    Style.TextAt(g,i==0 ? "X" : types[i].Substring(0,1),icon,Color.White,12,true,1);
                    Style.TextAt(g,types[i],new Rectangle(at+D(24),top-D(59),D(98),D(31)),Style.Muted,13,true);
                    at+=D(i==2 ? 129 : 90);
                }
                const string message="ファイルはこの PC 内で処理されます";
                Style.Symbol(g,"lock",w/2-D(140),h-D(39),D(17),Style.Muted);
                Style.TextAt(g,message,new Rectangle(D(140),h-D(52),w-D(280),D(43)),Style.Muted,13,false,1);
                return;
            }
            Style.Rule(g,D(142),D(14),D(142),D(34));
            Style.Rule(g,svn.Left-D(10),D(14),svn.Left-D(10),D(34));
            Style.Rule(g,0,D(DocumentTop)-1,railX,D(DocumentTop)-1);
            Style.Rule(g,0,bodyBottom,railX,bodyBottom);
            if (showRail)
            {
                int rw=w-railX;
                Style.TextAt(g,"差分一覧",new Rectangle(railX+D(16),D(ToolbarHeight),D(82),D(FileRowHeight)),Style.Ink,16,true);
                var chip=new Rectangle(railX+D(96),D(ToolbarHeight+FileRowHeight/2-13),Math.Min(D(115),rw-D(142)),D(26));
                string total=(list.Rows.Count==list.Rows.Total ? "" : list.Rows.Count.ToString("N0")+" / ")+list.Rows.Total.ToString("N0");
                chip.Width=Math.Min(chip.Width,D(20+Math.Max(2,total.Length)*8));
                Style.Box(g,chip,7,Style.Pale);Style.TextAt(g,total,chip,Style.Accent,12,true,1);
                Style.Box(g,new Rectangle(railX+D(11),D(DocumentTop),rw-D(22),D(SearchHeight)),8,Style.Canvas,search.Focused ? Style.Accent : Style.Line);
                Style.Symbol(g,"search",railX+D(20),D(DocumentTop+SearchHeight/2-8),D(16),Style.Muted);
                Style.Rule(g,railX,D(ListTop)-1,w,D(ListTop)-1);
                PaintRailStatus(g,w,h);
            }
            int nav=NavigationTop;
            if (spread.IsSheet)
            {
                Style.TextAt(g,"セル移動",new Rectangle(navX+D(4),nav,D(62),D(36)),Style.Muted,13);
                Style.Box(g,new Rectangle(navX+D(66),nav,D(112),D(36)),7,Style.Paper,number.Focused ? Style.Accent : Style.Line);
                string visible=spread.Address(spread.FirstCell)+" – "+spread.Address(spread.LastCell);
                Style.TextAt(g,visible,new Rectangle(navX+D(192),nav,back.Left-navX-D(196),D(36)),Style.Muted,12);
            }
            else
            {
                Style.Box(g,new Rectangle(navX+D(35),nav,D(71),D(36)),7,Style.Paper,Style.Line);
                Style.TextAt(g,"/ "+pages.ToString("N0"),new Rectangle(navX+D(113),nav,D(71),D(36)),Style.Muted,13);
            }
            PaintStatus(g,w,h);
        }

        void PaintRailStatus(Graphics g,int w,int h)
        {
            Style.Rule(g,railX,D(ToolbarHeight),railX,h-D(StatusHeight));
            Style.Rule(g,railX,h-D(ScanTop),w,h-D(ScanTop));
            Style.TextAt(g,scanStatus,new Rectangle(railX+D(15),h-D(80),w-railX-D(28),D(40)),Style.Muted,12);
        }

        void PaintStatus(Graphics g,int w,int h)
        {
            Style.Rule(g,0,h-D(StatusHeight),w,h-D(StatusHeight));
            var bar=new Rectangle(D(18),h-D(36),w-D(166),D(36));
            if (!busy)
            {
                int pos=w-D(13);
                var clock=new Rectangle(pos-D(107),bar.Y,D(107),bar.Height);
                Style.TextAt(g,elapsed,clock,Style.Muted,12,false,2);
                pos=clock.X;
                if (spread.IsSheet)
                {
                    Style.TextAt(g,"差分 "+list.Rows.Total.ToString("N0")+" 件",
                        new Rectangle(pos-D(146),bar.Y,D(146),bar.Height),Style.Muted,12,false,2);
                    pos-=D(146);
                }
                else
                {
                int[] counts=new int[Difference.Labels.Length];
                int[] colors=new int[counts.Length];
                foreach (var row in currentRows)
                {
                    counts[row.Category]++;
                    colors[row.Category]=row.Type;
                }
                for (int t=counts.Length-1;t>=0;t--)
                {
                    if (counts[t]==0) continue;
                    string label=Difference.Labels[t]+" "+counts[t];
                    int size=(int)Style.TextWidth(g,label,12)+D(31);
                    pos-=size;
                    Style.Box(g,new Rectangle(pos,h-D(22),D(8),D(8)),2,Style.Mark(colors[t]));
                    Style.TextAt(g,label,new Rectangle(pos+D(14),bar.Y,size-D(14),bar.Height),Style.Muted,12);
                }
                }
                bar.Width=pos-D(26);
            }
            string messageText=status;
            if (!showRail && !busy && !session.PendingRows)
                messageText+="     ·     "+scanStatus+(spread.IsSheet ? "" : "    差分 "+list.Rows.Total.ToString("N0")+" 件");
            Style.TextAt(g,messageText,bar,busy ? Style.Accent : Style.Muted,12,busy);
        }
    }
}
