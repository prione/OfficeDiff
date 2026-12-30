using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        const string WordBody = "word/document.xml";
        sealed class Line
        {
            public string Text;
            public int SkipStart,SkipEnd;
            public int[] Exact,Loose;
            public bool Fallback;
            public float X,Y,Size;
            public bool Bold;
            public Color Color;
            public XElement Picture,Shape;
            public bool Behind;
            public XElement Row;
            public RectangleF Rect;
            public RectangleF? CompareAt;
            public int Page,Prefix;
        }

        // A hyperlink or tracked insertion wraps runs. A nested textbox
        // belongs to its own paragraph and must not be emitted twice.
        static IEnumerable<XElement> WordRuns(XElement paragraph)
        {
            return paragraph.Descendants().Where(r=>r.Name.LocalName=="r" &&
                r.Ancestors().First(a=>a.Name.LocalName=="p")==paragraph &&
                !r.Ancestors().Any(a=>a.Name.LocalName=="del" || a.Name.LocalName=="Fallback"));
        }

        static bool Bold(XElement prop)
        {
            var b = Find(prop,"b");
            string val = Attr(b,"val");
            return b != null && val != "0" && val != "false" && val != "off";
        }

        void WordPicture(QuickCanvas canvas,Tile art,XElement drawing,RectangleF box,RectangleF? compareAt)
        {
            var wsp=Find(drawing,"wsp");
            if (wsp!=null && Child(wsp,"spPr")!=null)
            {
                var shapeNode=WordVector(Find(drawing,"docPr"),new XElement(Child(wsp,"spPr")),
                    Child(wsp,"style"),WordCaption(wsp,Attr(Child(wsp,"bodyPr"),"anchor")??"t"),box);
                DrawPageArt(canvas,art,WordBody,shapeNode,Transform2D.ScaleAt(0,0));
                return;
            }
            var ids=Find(drawing,"relIds");
            var custom=Find(drawing,"custGeom");
            if (ids==null && (custom==null || Find(drawing,"pic")!=null)) { QuickImage(canvas,WordBody,drawing,box,compareAt); return; }
            var extent=Find(drawing,"extent");
            float w=Emu(extent,"cx"),h=Emu(extent,"cy");
            if (w<=0 || h<=0) return;
            var origin=Transform2D.ScaleAt(box.X,box.Y,box.Width/w,box.Height/h);
            var size=new XElement("ext",new XAttribute("cx",w*12700),new XAttribute("cy",h*12700));
            if (ids!=null)
            {
                var frame=new XElement("graphicFrame",new XElement("xfrm",size),ids);
                DrawPageArt(canvas,art,WordBody,frame,origin);
                return;
            }
            var doc=Find(drawing,"docPr");
            var props=new XElement(custom.Parent);
            var xf=Child(props,"xfrm");
            var transform=new XElement("xfrm",xf==null ? null : xf.Attributes(),size);
            if (xf==null) props.AddFirst(transform); else xf.ReplaceWith(transform);
            var info=new XElement("cNvPr",doc==null ? null : doc.Attributes());
            var shape=new XElement("sp",new XElement("nvSpPr",info),props);
            DrawPageArt(canvas,art,WordBody,shape,origin);
        }

        static float VmlSize(XElement picture,string key)
        {
            string style = Attr(Find(picture,"shape"),"style") ?? "";
            foreach (string option in style.Split(';'))
            {
                string[] pair = option.Split(':');
                if (pair.Length != 2 || pair[0].Trim() != key) continue;
                string value = pair[1].Trim();
                float scale = value.EndsWith("in") ? 72 : value.EndsWith("px") ? .75f : 1;
                float size;
                if (Single.TryParse(value.TrimEnd('p','t','x','i','n'),NumberStyles.Float,
                    CultureInfo.InvariantCulture,out size) && size > 0 && size < 10000) return size*scale;
            }
            return 0;
        }

        // Paginate text in points. Only materialize bitmaps for the requested page.
        sealed class WordCursor
        {
            public float Top,Y;
            public Action Finish;
            public readonly List<Line> Text=new List<Line>();
            public readonly List<Line> Inline=new List<Line>();
        }

        IEnumerable<WordCursor> WordSteps(Package other,int count)
        {
            bool standalone=other==null;
            var root = wordRoot;
            var sect = Find(root,"sectPr");
            var margin = Find(sect,"pgMar");
            var size = Find(sect,"pgSz");
            float w = Number(size,"w",11906)/20, h = Number(size,"h",16838)/20;
            float left = Number(margin,"left",1440)/20, top = Number(margin,"top",1440)/20;
            float right = w - Number(margin,"right",1440)/20, bottom = h - Number(margin,"bottom",1440)/20;
            if (right-left < 30 || bottom-top < 30) throw new NotSupportedException("用紙サイズを確認してください。");
            var lines = new List<Line>();
            Action finish = delegate {
                var page = lines;
                if (page.Exists(l=>l.Behind))
                    page=page.Where(l=>l.Behind).Concat(page.Where(l=>!l.Behind)).ToList();
                views.Add(frame => {
                    var art=PageArt(frame,w,h);
                    using (var canvas = new QuickCanvas(frame,w,h))
                        foreach (var line in page)
                        {
                            stop.ThrowIfCancellationRequested();
                            if (line.Shape!=null) DrawPageArt(canvas,art,WordBody,line.Shape,Transform2D.ScaleAt(0,0));
                            else if (line.Row != null) TableRow(canvas,art,line.Row,line.Rect);
                            else if (line.Picture != null) WordPicture(canvas,art,line.Picture,line.Rect,line.CompareAt);
                            else if (line.Text!=null) canvas.Run(line.Text,line.X,line.Y,right,line.Size,line.Bold,line.Color,
                                standalone || line.Fallback || line.Exact!=null || line.Loose!=null,
                                line.SkipStart,line.SkipEnd,line.Exact,line.Loose);
                        }
                });
                lines = new List<Line>();
            };
            var cursor=new WordCursor { Y=top,Top=top,Finish=finish };
            // Run the same line wrapping for an inserted paragraph on both
            // sides, leaving its partner blank. This keeps soft page breaks
            // aligned without ever copying its text or pictures to the view.
            bool gap=false;
            Action<Line> add=l=>{
                lines.Add(gap ? new Line() : l);
                if (!gap && l.Text!=null) cursor.Text.Add(l);
            };
            for (int block=0;block<count;block++)
            {
                stop.ThrowIfCancellationRequested();
                cursor.Text.Clear();cursor.Inline.Clear();
                float y=cursor.Y;
                gap=wordBlocks[block]==null;
                var p=gap ? other.wordBlocks[block] : wordBlocks[block];
                if (p.Name.LocalName == "tr")
                {
                    float rh=p.Annotation<RowLayout>().Height;
                    if (y+rh > bottom && lines.Count > 0) { finish(); y = top; }
                    add(new Line { Row = p, Rect = new RectangleF(left,y,right-left,rh) });
                    cursor.Y=y+rh;
                    yield return cursor;
                    continue;
                }
                var pp = Child(p,"pPr");
                string style = Attr(Find(pp,"pStyle"),"val") ?? "";
                bool heading = style.StartsWith("Heading") || style == "Title";
                var spacing = Find(pp,"spacing");
                float indent = Math.Max(0,Number(Find(pp,"ind"),"left")/20);
                float x = left+indent, lineHeight = 0;
                y += Number(spacing,"before")/20;
                if (Find(pp,"pageBreakBefore") != null && lines.Count > 0) { finish(); y = top; }
                bool ended = false;
                foreach (var run in WordRuns(p))
                {
                    var props = Child(run,"rPr");
                    float pt = Math.Max(4,Math.Min(144,Number(Find(props,"sz"),"val",heading ? 36 : 22)/2));
                    bool bold = heading || Bold(props);
                    var ink = WordInk(Child(props,"color"),Color.Black);
                    foreach (var part in run.Elements())
                    {
                        string tag = part.Name.LocalName;
                        if (tag == "br" || tag == "cr")
                        {
                            if (Attr(part,"type") == "page") { finish(); y = top; ended = true; }
                            else
                            {
                                add(new Line { X=x,Y=y,Size=pt,Text="\n",Color=ink });
                                y += Math.Max(14,lineHeight);
                            }
                            x = left; lineHeight = 0;
                        }
                        else if (tag == "drawing" || tag == "pict")
                        {
                            if (tag=="pict")
                            {
                                var shape=WordVml(part,left,top,y);
                                if (shape!=null) { add(new Line {Shape=shape}); continue; }
                            }
                            var extent = Find(part,"extent");
                            float iw = Number(extent,"cx")/12700, ih = Number(extent,"cy")/12700;
                            var anchor=Child(part,"anchor");
                            if (anchor!=null)
                            {
                                float ax=WordOffset(Child(anchor,"positionH"),left,x);
                                float ay=WordOffset(Child(anchor,"positionV"),top,y);
                                add(new Line { Picture=part, Rect=new RectangleF(ax,ay,iw,ih), Behind=On(anchor,"behindDoc") });
                                continue;
                            }
                            if (tag == "pict") { iw = VmlSize(part,"width"); ih = VmlSize(part,"height"); }
                            if (iw <= 0 || ih <= 0) continue;
                            float factor = Math.Min(1,Math.Min((right-left)/iw,(bottom-top)/ih));
                            iw *= factor; ih *= factor;
                            if (x+iw > right) { x = left; y += lineHeight; lineHeight = 0; }
                            if (y+ih > bottom && lines.Count != 0) { finish(); y = top; x = left; }
                            var inline=new Line { Picture=part,Rect=new RectangleF(x,y,iw,ih),
                                Page=views.Count,Prefix=cursor.Text.Count };
                            if (!gap && Find(part,"inline")!=null && Find(part,"pic")!=null)
                                cursor.Inline.Add(inline);
                            add(inline);
                            x += iw; lineHeight = Math.Max(lineHeight,ih); ended = false;
                        }
                        else if (tag == "t" || tag == "tab")
                        {
                            string text = tag == "tab" ? "\t" : part.Value;
                            int pos = 0;
                            while (pos < text.Length)
                            {
                                if (x+pt > right && x > left) { y += lineHeight; x = left; lineHeight = 0; }
                                if (y+pt*1.3f > bottom && lines.Count != 0) { finish(); y = top; x = left; }
                                float origin = x;
                                int start = pos;
                                while (pos < text.Length && pos-start < 512)
                                {
                                    float step = pt*(text[pos]=='\t' ? 2.24f : text[pos] < 128 ? 0.56f : 1);
                                    if (pos > start && x+step > right) break;
                                    pos++;
                                    x += step;
                                }
                                add(new Line { X = origin, Y = y, Size = pt, Bold = bold, Color = ink,
                                    Text = text.Substring(start,pos-start) });
                                lineHeight = Math.Max(lineHeight,pt*1.55f);
                                ended = false;
                            }
                        }
                    }
                }
                if (!ended) y += Math.Max(14,lineHeight)+Number(spacing,"after",60)/20;
                cursor.Y=y;
                yield return cursor;
            }
            if (lines.Count > 0 || views.Count == 0) finish();
        }
    }
}
