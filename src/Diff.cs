using System;
using System.Text;

namespace OfficeDiff
{
    internal static partial class Diff
    {
        static bool Blank(char c) { return char.IsWhiteSpace(c) || c=='\u200b'; }

        static bool NameChar(char c)
        {
            return char.IsLetterOrDigit(c) || c=='_' || c=='\\' || c=='.' || c=='$';
        }

        // A space between two reference expressions is Excel's intersection
        // operator. Keep one separator, including after a range or a function.
        static bool Intersection(string s,int begin,int end)
        {
            if (begin==0 || end==s.Length || s.IndexOf(' ',begin,end-begin)<0) return false;
            char a=s[begin-1], b=s[end];
            bool left=NameChar(a) || a==']' || a==')' || a=='#';
            bool right=NameChar(b) || b=='[' || b=='\'' || b=='(';
            return left && right;
        }

        public static string WithoutSpaces(string s, bool formula = false)
        {
            StringBuilder result=null;
            int start=0,depth=0;
            char quote='\0';
            for (int i=0;i<s.Length;i++)
            {
                char c=s[i];
                if (formula)
                {
                    // Excel quotes doubled delimiters. Within structured
                    // references an apostrophe escapes a single special char.
                    if (quote!='\0')
                    {
                        if (c==quote)
                        {
                            if (i+1<s.Length && s[i+1]==quote) i++;
                            else quote='\0';
                        }
                        continue;
                    }
                    if (depth>0)
                    {
                        if (c=='\'' && i+1<s.Length && "[]'#@".IndexOf(s[i+1])>=0) i++;
                        else if (c=='[') depth++;
                        else if (c==']') depth--;
                        continue;
                    }
                    if (c=='[') { depth=1;continue; }
                    if (c=='"' || c=='\'') { quote=c;continue; }
                }
                if (!Blank(c)) continue;
                int end=i+1;
                while (end<s.Length && Blank(s[end])) end++;
                bool keep=formula && Intersection(s,i,end);
                if (!keep || end!=i+1)
                {
                    if (result==null) result=new StringBuilder(s.Length);
                    result.Append(s,start,i-start);
                    if (keep) result.Append(' ');
                    start=end;
                }
                i=end-1;
            }
            return result==null ? s : result.Append(s,start,s.Length-start).ToString();
        }
    }
}
