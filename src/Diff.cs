using System;
using System.Text;

namespace OfficeDiff
{
    internal static partial class Diff
    {
        // Avoid allocating new strings for ordinary numbers and short cell values.
        public static string WithoutSpaces(string s, bool formula = false)
        {
            StringBuilder b = null;
            bool quoted = false, sheet = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (formula && !sheet && c == '"') quoted = !quoted;
                if (formula && !quoted && c == '\'') sheet = !sheet;
                if (!quoted && !sheet && (char.IsWhiteSpace(c) || c == '\u200b'))
                {
                    if (b == null) b = new StringBuilder(s, 0, i, s.Length);
                }
                else if (b != null) b.Append(c);
            }
            return b == null ? s : b.ToString();
        }
    }
}
