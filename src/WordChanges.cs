using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        struct Letter
        {
            public Line Line;
            public int Offset;
            public char Code { get { return Line.Text[Offset]; } }
        }

        // Match before splitting into visible pages. Only changed lines keep
        // character tags. A negative tag denotes an ink-only change.
        static Letter[] Letters(List<Line> lines,bool ignore)
        {
            int count=0;
            foreach (var line in lines) count+=line.Text.Length;
            var text=new Letter[count];
            int n=0;
            foreach (var line in lines)
                for (int i=0;i<line.Text.Length;i++)
                {
                    char c=line.Text[i];
                    if (ignore && (Char.IsWhiteSpace(c) || c=='\u200b')) continue;
                    text[n++]=new Letter {Line=line,Offset=i};
                }
            if (n<count) Array.Resize(ref text,n);
            return text;
        }

        static void Tag(Letter letter,int id,bool ignore)
        {
            var line=letter.Line;
            var ids=ignore ? line.Loose : line.Exact;
            if (ids==null)
            {
                ids=new int[line.Text.Length];
                if (ignore) line.Loose=ids;else line.Exact=ids;
            }
            ids[letter.Offset]=id;
        }

        static void CompareLetters(Letter[] a,Letter[] b,bool ignore,ref int sequence,CancellationToken token)
        {
            int i=0,m=a.Length,n=b.Length;
            int[] partner=new int[m];
            while (i<m && i<n && a[i].Code==b[i].Code) { partner[i]=i+1;i++; }
            while (m>i && n>i && a[m-1].Code==b[n-1].Code) partner[--m]=n--;
            if (m>i && n>i && !Alignment.Myers(m-i,n-i,(x,y)=>a[i+x].Code==b[i+y].Code,
                (x,y)=>partner[i+x]=i+y+1,token,384))
            {
                // For edits beyond the trace budget, re-anchor on common
                // character runs and run a local diff between those anchors.
                var xkeys=new long[m-i];var ykeys=new long[n-i];
                for(int x=0;x<xkeys.Length;x++) xkeys[x]=a[i+x].Code+1;
                for(int y=0;y<ykeys.Length;y++) ykeys[y]=b[i+y].Code+1;
                var plan=Alignment.Join(xkeys,ykeys,token);
                for(int k=0;k<plan.Length;k++)
                {
                    int u=plan.Left.Source(k),v=plan.Right.Source(k);
                    if (u>=0 && v>=0 && xkeys[u]==ykeys[v]) partner[i+u]=i+v+1;
                }
            }
            int left=0,right=0,ink=0;
            for (int k=0;k<=partner.Length;k++)
            {
                if (k<partner.Length && partner[k]==0) continue;
                int dest=k==partner.Length ? b.Length : partner[k]-1;
                if (left<k || right<dest)
                {
                    int id=++sequence;
                    while (left<k) Tag(a[left++],id,ignore);
                    while (right<dest) Tag(b[right++],id,ignore);
                    ink=0;
                }
                if (k==partner.Length) break;
                if (a[k].Line.Color.ToArgb()!=b[dest].Line.Color.ToArgb() && !Char.IsWhiteSpace(a[k].Code))
                {
                    if (ink==0) ink=-(++sequence);
                    Tag(a[k],ink,ignore);Tag(b[dest],ink,ignore);
                }
                else ink=0;
                left++;right++;
            }
        }

        static void CompareBlock(List<Line> a,List<Line> b,ref int sequence,CancellationToken token)
        {
            if (a.Count==b.Count && !a.Where((t,i)=>t.Text!=b[i].Text ||
                t.Color.ToArgb()!=b[i].Color.ToArgb()).Any()) return;
            // Never allocate a quadratic matrix or keep a second document
            // in memory. Very long paragraphs use the bounded page fallback.
            if (a.Sum(l=>l.Text.Length)>131072 || b.Sum(l=>l.Text.Length)>131072)
            {
                TrimCommon(a,b,false);TrimCommon(a,b,true);
                foreach (var t in a.Concat(b)) t.Fallback=true;
                return;
            }
            var left=Letters(a,false);var right=Letters(b,false);
            CompareLetters(left,right,false,ref sequence,token);
            if (left.Any(c=>Char.IsWhiteSpace(c.Code) || c.Code=='\u200b') ||
                right.Any(c=>Char.IsWhiteSpace(c.Code) || c.Code=='\u200b'))
                CompareLetters(Letters(a,true),Letters(b,true),true,ref sequence,token);
            else foreach (var t in a.Concat(b)) t.Loose=t.Exact;
        }
    }
}
