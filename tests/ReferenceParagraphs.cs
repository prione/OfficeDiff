using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        void Word()
        {
            const string main = "word/document.xml";
            var extras = new List<string>();
            Paragraphs(main, doc.Add("本文"), false, extras);
            foreach (string path in Links(main).Values)
                if (path == "word/footnotes.xml" || path == "word/endnotes.xml") extras.Add(path);
            int header = 0, footer = 0;
            foreach (string path in extras)
            {
                string name = Path.GetFileName(path);
                string label = name == "footnotes.xml" ? "脚注" : name == "endnotes.xml" ? "文末脚注" :
                    name.StartsWith("header", StringComparison.OrdinalIgnoreCase) ? "ヘッダー " + (++header) :
                    "フッター " + (++footer);
                Paragraphs(path, doc.Add(label), false);
            }
        }

        void PowerPoint()
        {
            const string main = "ppt/presentation.xml";
            int slide = 0;
            using (var r = Reader(main))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element || r.LocalName != "sldId" || RelId(r) == null) continue;
                    string path = Resolve(main, RelId(r));
                    string label = "スライド " + (++slide);
                    string slideId = r.GetAttribute("id");
                    var slidePart = doc.Add(label);
                    slidePart.SlideId = slideId;
                    Paragraphs(path, slidePart, false);
                    foreach (string linked in Links(path).Values)
                        if (linked.StartsWith("ppt/notesSlides/", StringComparison.Ordinal))
                        {
                            var notes = doc.Add(label + "  ノート");
                            notes.SlideId = slideId == null ? null : slideId + "/notes";
                            Paragraphs(linked, notes, false);
                        }
                }
        }

        void Paragraphs(string path, Section section, bool drawing, List<string> extras = null)
        {
            var list = drawing ? section.Shapes : section.Text;
            int number = list.Count, depth = -1;
            string location = "", anchor = "";
            var text = new StringBuilder();
            using (var r = Reader(path))
                while (r.Read())
                {
                    if (r.NodeType == XmlNodeType.EndElement && r.Depth == depth)
                    {
                        if (text.Length != 0) list.Add(new Item(location, text.ToString()));
                        depth = -1;
                        text.Clear();
                        continue;
                    }
                    if (r.NodeType != XmlNodeType.Element) continue;
                    string tag = r.LocalName;
                    if (tag == "Fallback" || tag == "del" || tag == "moveFrom")
                    {
                        SkipTree(r);
                        continue;
                    }
                    if (extras != null && (tag == "headerReference" || tag == "footerReference"))
                    {
                        string target = Resolve(path, RelId(r));
                        if (!extras.Contains(target)) extras.Add(target);
                    }
                    if (drawing && (tag == "twoCellAnchor" || tag == "oneCellAnchor" || tag == "absoluteAnchor"))
                        anchor = "";
                    if (drawing && tag == "from") anchor = Anchor(r);
                    if (tag == "p" && depth < 0)
                    {
                        location = (drawing ? anchor + " 図形 " : "段落 ") + (++number);
                        if (!r.IsEmptyElement) depth = r.Depth;
                    }
                    else if (tag == "t" && depth >= 0) text.Append(r.ReadString());
                    else if (tag == "tab" && depth >= 0) text.Append('\t');
                    else if ((tag == "br" || tag == "cr") && depth >= 0) text.Append('\n');
                    else if (IsPicture(r))
                        Picture(r, path, section, drawing ? anchor : doc.Kind == "Word" ? location : "");
                }
        }

        static string Anchor(XmlReader r)
        {
            int col = -1, row = -1;
            using (var a = r.ReadSubtree())
                while (a.Read())
                {
                    if (a.NodeType != XmlNodeType.Element) continue;
                    if (a.LocalName == "col") col = Int32.Parse(a.ReadString());
                    if (a.LocalName == "row") row = Int32.Parse(a.ReadString());
                }
            return col < 0 || row < 0 ? "" : Column(col + 1) + (row + 1);
        }
    }
}
