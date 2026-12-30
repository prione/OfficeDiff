using System;
using System.Drawing;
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

        // A1 notation for both XML references and the jump field. Stop
        // immediately on overflow without allocating on the cell read path.
        internal static Point Address(string text)
        {
            int col=0,row=0,i=0;
            if (String.IsNullOrEmpty(text)) return new Point(-1,-1);
            if (i<text.Length && text[i]=='$') i++;
            while (i<text.Length)
            {
                char c=text[i];
                if (c>='a' && c<='z') c=(char)('A'+c-'a');
                if (c<'A' || c>'Z') break;
                col=col*26+(c-'A'+1);
                i++;
                if (col>16384) return new Point(-1,-1);
            }
            if (i<text.Length && text[i]=='$') i++;
            while (i<text.Length && text[i]>='0' && text[i]<='9')
            {
                row=row*10+(text[i++]-'0');
                if (row>1048576) return new Point(-1,-1);
            }
            if (i!=text.Length || row==0 || col==0) return new Point(-1,-1);
            return new Point(col-1,row-1);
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
