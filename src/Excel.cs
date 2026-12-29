using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        void Excel()
        {
            const string main = "xl/workbook.xml";
            ReadCellPictures();
            var strings = new List<string>();
            const string shared = "xl/sharedStrings.xml";
            if (zip.GetEntry(shared) != null)
                using (var r = Reader(shared))
                    while (r.Read())
                        if (r.NodeType == XmlNodeType.Element && r.LocalName == "si")
                            strings.Add(RichString(r));
            using (var r = Reader(main))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element || r.LocalName != "sheet") continue;
                    string path = Resolve(main, RelId(r));
                    var section = doc.Add(r["name"]);
                    Sheet(path, section, strings);
                    List<PlacedImage> images;
                    if (placed.TryGetValue(section.Name,out images))
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                            for (int i=0; i<images.Count; i++)
                            {
                                var image = images[i];
                                var hash = Convert.ToBase64String(sha.ComputeHash(image.Bytes));
                                var address = Column(1+(int)(image.Bounds.X/CellWidth))+(1+(int)(image.Bounds.Y/CellHeight));
                                section.Images.Add(new Item(address+"  画像 "+(i+1),hash,"xls:"+i+":"+section.Name));
                            }
                }
        }

        static string RichString(XmlReader r)
        {
            if (r.IsEmptyElement) return "";
            string first = null;
            StringBuilder runs = null;
            int depth = r.Depth;
            while (r.Read() && r.Depth > depth)
            {
                if (r.NodeType != XmlNodeType.Element) continue;
                if (r.LocalName == "rPh") SkipTree(r);
                else if (r.LocalName == "t")
                {
                    if (first == null) first = r.ReadString();
                    else
                    {
                        if (runs == null) runs = new StringBuilder(first);
                        runs.Append(r.ReadString());
                    }
                }
            }
            return runs == null ? first ?? "" : runs.ToString();
        }

        internal static string Column(int col)
        {
            string s = "";
            while (col > 0)
            {
                col--;
                s = (char)('A' + col % 26) + s;
                col /= 26;
            }
            return s;
        }

        void Sheet(string path, Section section, List<string> strings)
        {
            int row = 0, col = 0;
            var formulas = new Dictionary<string, string>();
            using (var r = Reader(path))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    if (r.LocalName == "row")
                    {
                        col = 0;
                        row = r["r"] == null ? row + 1 : Int32.Parse(r["r"]);
                    }
                    else if (r.LocalName == "c")
                    {
                        string address = r["r"];
                        if (address == null) address = Column(++col) + row;
                        else
                        {
                            col = 0;
                            foreach (char c in address)
                            {
                                if (c < 'A' || c > 'Z') break;
                                col = col * 26 + c - 'A' + 1;
                            }
                        }
                        if (cellPictures.Count != 0 && r["vm"] != null)
                        {
                            string picture;
                            if (cellPictures.TryGetValue(Int32.Parse(r["vm"]), out picture))
                            {
                                Picture(picture, section, address);
                                SkipTree(r);
                                continue;
                            }
                            Warn("一部のセル内リッチデータは比較対象外です。");
                        }
                        if (r.IsEmptyElement) continue;
                        string type = r["t"], value = "", formula = null;
                        int depth = r.Depth;
                        while (r.Read() && r.Depth > depth)
                        {
                            if (r.NodeType != XmlNodeType.Element) continue;
                            if (r.LocalName == "is") value = RichString(r);
                            else if (r.LocalName == "v") value = r.ReadString();
                            else if (r.LocalName == "f")
                            {
                                string group = r["t"] == "shared" ? r["si"] : null;
                                formula = r.ReadString();
                                if (group != null)
                                {
                                    if (formula.Length > 0) formulas[group] = address;
                                    else if (formulas.ContainsKey(group)) formula = "共有数式 (" + formulas[group] + ")";
                                }
                            }
                        }
                        // Ignore a formula's cached result: it can change on a mere recalculation.
                        bool calculated = !String.IsNullOrEmpty(formula);
                        if (calculated) value = "=" + formula;
                        else if (value.Length == 0) continue;
                        else if (type == "s")
                        {
                            int index;
                            if (!Int32.TryParse(value, out index) || index < 0 || index >= strings.Count)
                                throw new InvalidDataException(address + " の共有文字列が不正です。");
                            value = strings[index];
                        }
                        else if (type == "b") value = value == "1" ? "TRUE" : "FALSE";
                        if (value.Length != 0) section.Text.Add(new Item(address, value, null, calculated));
                    }
                    else if (r.LocalName == "drawing")
                        Paragraphs(Resolve(path, RelId(r)), section, true);
                    else if (r.LocalName == "picture") Picture(r, path, section, "背景");
                }
        }
    }
}
