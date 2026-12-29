
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace OfficeDiff
{
    static class Style
    {
        public static float Scale=1;
        public static int D(int n) { return (int)Math.Round(n*Scale); }
        public static bool Dark;
        public static Color C(int rgb) { return Color.FromArgb(unchecked((int)0xff000000)|rgb); }
        public static Color Mix(int day,int night) { return C(Dark ? night : day); }
        public static Color Paper { get { return Mix(0xffffff,0x1a2030); } }
        public static Color Canvas { get { return Mix(0xf5f7fc,0x121725); } }
        public static Color Well { get { return Mix(0xecf0f7,0x0f1420); } }
        public static Color Ink { get { return Mix(0x1c2542,0xf3f5ff); } }
        public static Color Muted { get { return Mix(0x63718d,0xaab5cf); } }
        public static Color Line { get { return Mix(0xdfe5f1,0x333c53); } }
        public static Color Pale { get { return Mix(0xeeeeff,0x30315d); } }
        public static Color Accent { get { return Mix(0x4e4ad5,0xb2acff); } }
        public static Color Primary { get { return C(0x5652df); } }
        public static Color Role(int i) { return i==0 ? Mix(0xc73656,0xff90a4) : Mix(0x007d67,0x56dfc0); }
        public static Color Wash(int i) { return i==0 ? Mix(0xffeef2,0x442333) : Mix(0xe3f9f2,0x173b39); }
        public static Color Mark(int type,int side=0)
        {
            return C(type==0 ? (side==0 ? 0xe83e60 : 0x00aa84) : type==1 ? 0x9047db :
                type==2 ? 0x029799 : type==3 ? 0xea8119 : 0x2777d7);
        }

        // libgdiplus shares native text layout state between off-screen and
        // UI graphics. Keep its font operations serialized on Mono. Windows
        // GDI+ can continue using independent UI and worker font objects.
        internal static readonly object TextGate=new object();
        internal static readonly object CanvasGate=Environment.OSVersion.Platform==PlatformID.Win32NT
            ? new object() : TextGate;

        public static float TextWidth(Graphics g,string value,int pixels,bool bold=false)
        {
            lock (TextGate) return g.MeasureString(value,Face(pixels,bold)).Width;
        }

        static readonly Dictionary<int,Font> fonts=new Dictionary<int,Font>();
        public static Font Face(int pixels,bool bold=false)
        {
            int key=bold ? -pixels : pixels;
            Font f;
            if (!fonts.TryGetValue(key,out f))
            {
                string name=Environment.OSVersion.Platform==PlatformID.Win32NT ? "Yu Gothic UI" : "Noto Sans CJK JP";
                lock (TextGate) fonts[key]=f=new Font(name,Scale*pixels,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel);
            }
            return f;
        }
        public static void Quality(Graphics g)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
        }
        public static void TextAt(Graphics g,string s,Rectangle r,Color color,int px=13,bool bold=false,int align=0,bool wrap=false)
        {
            if (String.IsNullOrEmpty(s) || r.Width<=0 || r.Height<=0) return;
            using (var b=new SolidBrush(color))
            using (var format=new StringFormat(wrap ? StringFormatFlags.LineLimit : StringFormatFlags.NoWrap))
            {
                format.Alignment=(StringAlignment)align;
                format.LineAlignment=StringAlignment.Center;
                format.Trimming=StringTrimming.EllipsisCharacter;
                lock (TextGate) g.DrawString(s,Face(px,bold),b,r,format);
            }
        }
        public static void Box(Graphics g,Rectangle r,int radius,Color fill,Color edge=default(Color))
        {
            if (r.Width<2 || r.Height<2) return;
            int d=Math.Max(1,Math.Min(D(radius*2),Math.Min(r.Height,r.Width)-1));
            using (var path=new GraphicsPath())
            using (var b=new SolidBrush(fill))
            {
                int right=r.Right-1,bottom=r.Bottom-1;
                path.AddArc(r.Left,r.Top,d,d,180,90);
                path.AddArc(right-d,r.Top,d,d,270,90);
                path.AddArc(right-d,bottom-d,d,d,0,90);
                path.AddArc(r.Left,bottom-d,d,d,90,90);
                path.CloseFigure();
                g.FillPath(b,path);
                if (!edge.IsEmpty) using (var pen=new Pen(edge)) g.DrawPath(pen,path);
            }
        }
        public static void Rule(Graphics g,int x,int y,int right,int bottom)
        { using (var pen=new Pen(Line)) g.DrawLine(pen,x,y,right,bottom); }

        public static void Symbol(Graphics g,string name,int x,int y,int size,Color color)
        {
            var state=g.Save();
            g.TranslateTransform(x,y);
            g.ScaleTransform(size/20f,size/20f);
            using (var p=new Pen(color,1.65f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            {
                Action<int,int,int,int> l=(a,b,c,d)=>g.DrawLine(p,a,b,c,d);
                switch(name)
                {
                    case "plus": l(10,3,10,17);l(3,10,17,10);break;
                    case "minus": l(3,10,17,10);break;
                    case "return": l(3,10,17,10);l(3,10,10,3);l(3,10,10,17);break;
                    case "open":
                        l(2,16,2,4);l(2,4,8,4);l(8,4,10,6);l(10,6,16,6);l(16,6,16,8);
                        l(2,16,5,9);l(5,9,19,9);l(19,9,16,16);l(16,16,2,16);break;
                    case "pencil":
                        l(3,13,13,3);l(13,3,17,7);l(17,7,7,17);l(7,17,2,18);l(2,18,3,13);
                        l(11,5,15,9);break;
                    case "swap":
                        l(3,6,17,6);l(17,6,14,3);l(3,14,17,14);l(3,14,6,17);break;
                    case "panel": g.DrawRectangle(p,2,3,16,14);l(12,3,12,17);break;
                    case "search": g.DrawEllipse(p,2,2,11,11);l(12,12,18,18);break;
                    case "close": l(5,5,15,15);l(5,15,15,5);break;
                    case "down": l(5,8,10,13);l(10,13,15,8);break;
                    case "left": l(12,5,7,10);l(7,10,12,15);break;
                    case "right": l(8,5,13,10);l(13,10,8,15);break;
                    case "prev": l(10,3,10,17);l(5,8,10,3);l(10,3,15,8);break;
                    case "next": l(10,3,10,17);l(5,12,10,17);l(10,17,15,12);break;
                    case "eye": g.DrawBezier(p,1,10,6,1,14,1,19,10);g.DrawBezier(p,1,10,6,19,14,19,19,10);g.DrawEllipse(p,7,7,6,6);break;
                    case "tick": l(4,10,8,14);l(8,14,16,6);break;
                    case "svn": g.DrawEllipse(p,2,13,5,5);g.DrawEllipse(p,13,2,5,5);l(4,2,4,13);g.DrawBezier(p,7,15,13,15,15,13,15,7);break;
                    case "sun":
                        g.DrawEllipse(p,6,6,8,8);
                        for(int i=0;i<8;i++) {g.TranslateTransform(10,10);g.RotateTransform(45);g.TranslateTransform(-10,-10);l(10,1,10,3);}
                        break;
                    case "moon": g.DrawArc(p,2,2,16,16,20,236);g.DrawBezier(p,8,2,5,8,11,15,18,13);break;
                    case "sample": g.DrawRectangle(p,3,2,14,16);l(3,8,17,8);l(3,13,17,13);l(9,8,9,18);break;
                    case "copy": g.DrawRectangle(p,7,7,10,11);l(4,13,3,13);l(3,13,3,2);l(3,2,13,2);l(13,2,13,4);break;
                    case "lock": g.DrawRectangle(p,4,9,12,9);g.DrawArc(p,6,2,8,9,180,180);l(6,6,6,9);l(14,6,14,9);l(10,12,10,14);break;
                }
            }
            g.Restore(state);
        }
    }

    enum Tone { Plain, Outline, Solid, Toggle, Check, Menu, Name, Card }

    sealed class ActionButton : Button
    {
        public Tone Tone;
        public string Glyph;
        public int Side;
        public bool Active,Over,OnCanvas;
        bool hover;
        static int D(int n) { return Style.D(n); }
        public ActionButton()
        {
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            Cursor=Cursors.Hand;
            UseMnemonic=false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true;Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false;Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            Style.Quality(g);
            var r=ClientRectangle;
            int mid=r.Height/2;
            bool hot=(hover && Enabled) || Over;
            bool card=Tone==Tone.Card;
            g.Clear(card || OnCanvas ? Style.Canvas : Style.Paper);
            if (card) { PaintCard(g,r,hot);return; }
            var fg=Enabled ? Style.Ink : Style.Mix(0xadb8ce,0x505a74);
            bool primary=Tone==Tone.Solid;
            bool outline=Tone==Tone.Outline || Tone==Tone.Menu;
            var fill=primary ? (Enabled ? (hot ? Style.C(0x413dcc) : Style.Primary) : Style.Mix(0xc1c1f2,0x393f73)) :
                Tone==Tone.Toggle && Active ? Style.Pale : OnCanvas ? (hot ? Style.Pale : Style.Canvas) :
                hot ? Style.Canvas : Style.Paper;
            if (primary) fg=Color.White;
            else if (Tone==Tone.Toggle && Active) fg=Style.Accent;
            else if (Tone==Tone.Plain && Enabled) fg=hot ? Style.Accent : Style.Muted;
            Style.Box(g,r,8,fill,Focused && ShowFocusCues || Over ? Style.Accent : outline ? Style.Line : Color.Empty);
            if (Tone==Tone.Name)
            {
                bool narrow=Width<D(265);
                int x=D(Side==0 ? (narrow ? 8 : 18) : (narrow ? 21 : 30));
                var chip=new Rectangle(x,mid-D(13),D(narrow ? 32 : 66),D(26));
                Style.Box(g,chip,6,Style.Wash(Side));
                string role=Side==0 ? "前" : "後";
                Style.TextAt(g,narrow ? role : "変更"+role,chip,Style.Role(Side),12,true,1);
                int left=chip.Right+D(narrow ? 6 : 12);
                Style.TextAt(g,Text,new Rectangle(left,0,Math.Max(1,Width-left-D(3)),Height),fg,14,true);
                return;
            }
            if (Tone==Tone.Menu)
            {
                if (Width<D(60))
                {
                    Style.Symbol(g,"sample",(Width-D(18))/2,mid-D(9),D(18),fg);
                    return;
                }
                Style.TextAt(g,Text,new Rectangle(D(10),0,Width-D(34),Height),fg,13,true);
                Style.Symbol(g,"down",Width-D(23),mid-D(8),D(16),fg);
                return;
            }
            if (Tone==Tone.Check)
            {
                Style.Box(g,new Rectangle(D(4),mid-D(8),D(16),D(16)),4,Active ? Style.Primary : Style.Paper,Active ? Style.Primary : Style.Muted);
                if (Active) Style.Symbol(g,"tick",D(4),mid-D(8),D(16),Color.White);
                Style.TextAt(g,Text,new Rectangle(D(27),0,Width-D(27),Height),fg,13,true);
                return;
            }
            if (!String.IsNullOrEmpty(Glyph))
            {
                int icon=D(18);
                int x=Text.Length==0 ? (Width-icon)/2 : Math.Max(D(5),(int)((Width-icon-D(6)-Style.TextWidth(g,Text,13,true))/2));
                Style.Symbol(g,Glyph,x,mid-icon/2,icon,fg);
                r.X=x+icon+D(6);r.Width=Width-r.X-D(3);
                Style.TextAt(g,Text,r,fg,13,true);
            }
            else Style.TextAt(g,Text,r,fg,13,true,1);
        }

        void PaintCard(Graphics g,Rectangle r,bool hot)
        {
            r.Inflate(-D(3),-D(4));
            var edge=Style.Role(Side);
            var shadow=r;shadow.Offset(0,D(3));
            Style.Box(g,shadow,18,Color.FromArgb(12,Style.C(0x38466b)));
            Style.Box(g,r,18,Style.Paper,hot || Focused && ShowFocusCues ? edge : Style.Line);
            var chip=new Rectangle(D(23),D(22),D(68),D(27));
            Style.Box(g,chip,7,Style.Wash(Side));
            Style.TextAt(g,Side==0 ? "変更前" : "変更後",chip,edge,12,true,1);
            int cx=Width/2,cy=Height/2-D(23);
            var state=g.Save();
            g.TranslateTransform(cx,cy);g.ScaleTransform(Style.Scale,Style.Scale);
            using (var wash=new SolidBrush(Style.Wash(Side)))
            using (var ink=new SolidBrush(Style.Paper))
            using (var pen=new Pen(Style.Mix(Side==0 ? 0xe96178 : 0x0cad91,Side==0 ? 0xf593a7 : 0x56dfc0),1.8f))
            {
                g.FillEllipse(wash,-63,-44,126,92);
                var saved=g.Save();g.RotateTransform(Side==0 ? -16 : 16);
                g.FillRectangle(wash,-31,-36,62,75);
                g.DrawRectangle(pen,-31,-36,62,75);g.Restore(saved);
                g.RotateTransform(Side==0 ? 5 : -5);
                var paper=new[]{new Point(-30,-40),new Point(10,-40),new Point(30,-20),new Point(30,39),new Point(-30,39)};
                g.FillPolygon(ink,paper);g.DrawPolygon(pen,paper);
                g.DrawLines(pen,new[]{new Point(10,-40),new Point(10,-20),new Point(30,-20)});
                pen.Width=3;
                for (int i=0;i<4;i++) g.DrawLine(pen,-17,-9+i*11,i==0 ? 1 : i==3 ? 8 : 17,-9+i*11);
                using (var b=new SolidBrush(pen.Color)) g.FillEllipse(b,16,19,32,32);
                pen.Color=Style.Paper;g.DrawEllipse(pen,16,19,32,32);
                if (Text=="") { g.DrawLine(pen,32,28,32,42); g.DrawLine(pen,25,35,39,35); }
                else g.DrawLines(pen,new[]{new Point(25,34),new Point(30,39),new Point(39,30)});
            }
            g.Restore(state);
            Style.TextAt(g,Text=="" ? "ファイルを選択" : Text,new Rectangle(D(20),Height-D(86),Width-D(40),D(34)),Style.Ink,17,true,1);
            Style.TextAt(g,Text=="" ? "またはここにドロップ" : "クリックして変更",new Rectangle(D(14),Height-D(53),Width-D(28),D(26)),Style.Muted,13,false,1);
        }
    }
}
