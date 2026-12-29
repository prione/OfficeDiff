using System.Text;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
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
    }
}
