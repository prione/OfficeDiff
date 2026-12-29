using System;
using System.Collections.Generic;
using System.Threading;

namespace OfficeDiff
{
    // Store only discontinuities. A single insertion on a long sheet needs
    // just one gap, with no per-cell state retained by the comparison.
    internal sealed partial class Alignment
    {
        struct Gap
        {
            public int Start,Source,Length;
        }
        public sealed class Map
        {
            readonly List<Gap> gaps=new List<Gap>();
            int[] order,inverse;
            HashSet<int> moves;
            public bool Shifted { get { return order!=null || gaps.Count!=0; } }
            public bool Moved(int position) { return moves!=null && moves.Contains(position); }
            internal void Permute(List<int> slots,HashSet<int> changes)
            {
                order=slots.ToArray();
                inverse=new int[order.Length-Extra];
                for (int i=0;i<order.Length;i++)
                    if (order[i]>=0) inverse[order[i]]=i;
                moves=changes;
            }
            public int Extra { get; private set; }
            internal void Insert(int source,int length)
            {
                int i=gaps.Count-1;
                if (i>=0 && gaps[i].Source==source)
                {
                    var gap=gaps[i];
                    gap.Length+=length;
                    gaps[i]=gap;
                }
                else gaps.Add(new Gap { Source=source,Start=source+Extra,Length=length });
                Extra+=length;
            }
            public int Source(int position)
            {
                if (order!=null) return position<order.Length ? order[position] : position-Extra;
                int l=0,r=gaps.Count;
                while (l<r)
                {
                    int m=(l+r)/2;
                    if (gaps[m].Start<=position) l=m+1; else r=m;
                }
                if (l==0) return position;
                Gap gap=gaps[l-1];
                int d=position-gap.Start-gap.Length;
                return d<0 ? -1 : gap.Source+d;
            }
            public int Position(int source)
            {
                if (inverse!=null) return source<inverse.Length ? inverse[source] : source+Extra;
                int l=0,r=gaps.Count;
                while (l<r)
                {
                    int m=(l+r)/2;
                    if (gaps[m].Source<=source) l=m+1; else r=m;
                }
                if (l==0) return source;
                Gap gap=gaps[l-1];
                return gap.Start+gap.Length+source-gap.Source;
            }
        }

        public readonly Map Left=new Map(),Right=new Map();
        public int Length;
        public bool Shifted { get { return Left.Shifted || Right.Shifted; } }

        // Prefer the most informative matching row, rather than assuming
        // that headers are unique or that the first row is never inserted.
        public static Alignment Columns(long[][] a,long[][] b,CancellationToken token)
        {
            int score=-1;
            Alignment best=null;
            int m=Math.Min(8,a.Length),n=Math.Min(8,b.Length);
            for (int i=0;i<m;i++)
                for (int j=0;j<n;j++)
                {
                    if (i!=j && a.Length==b.Length && score>0) continue;
                    var trial=Join(a[i],b[j],token,false,null,true);
                    int hits=0;
                    var distinct=new HashSet<long>();
                    for (int k=0;k<trial.Length;k++)
                    {
                        int x=trial.Left.Source(k),y=trial.Right.Source(k);
                        if (x>=0 && y>=0 && a[i][x]!=0 && a[i][x]==b[j][y]) { hits++;distinct.Add(a[i][x]); }
                    }
                    int quality=2*(hits+distinct.Count)-trial.Left.Extra-trial.Right.Extra;
                    if (best==null || quality>score) { best=trial;score=quality; }
                    if (distinct.Count==Math.Min(a[i].Length,b[j].Length)) return best;
                }
            return best;
        }

        // Fingerprints suggest correspondences only. Values, styles and graphics
        // are always compared again at their aligned locations.
        public static long Key(long state,string text)
        {
            if (String.IsNullOrEmpty(text)) return state;
            unchecked
            {
                foreach (char c in text)
                    if (!Char.IsWhiteSpace(c) && c!='\u200b') state=state*1000003+c;
            }
            return state;
        }

        static int Run(long[] a,int i,long[] b,int j,int endA,int endB)
        {
            if (i>=endA || j>=endB || a[i]==0 || a[i]!=b[j]) return 0;
            int n=1;
            while (n<5 && i+n<endA && j+n<endB && a[i+n]!=0 && a[i+n]==b[j+n]) n++;
            return n;
        }

        // Keep the common ends, then look for local matching runs. The net
        // length difference is also tested for large pasted blocks. This avoids
        // allocating an N by M edit table when most values have changed.
        static Alignment LargeJoin(long[] a,long[] b,CancellationToken token)
        {
            int m=a.Length,n=b.Length,i=0,j=0;
            var plan=new Alignment { Length=m };
            while (i<m && i<n && a[i]==b[i]) i++;
            j=i;
            while (m>i && n>j && a[m-1]==b[n-1]) { m--;n--; }
            if (i==0 && m==n && m==a.Length && m==b.Length)
            {
                // Do not turn a uniform increment of a numeric series into
                // deletion of the first row and insertion of the last one.
                bool fixedPoint=false;
                for (int k=0;k<m;k++) if (a[k]!=0 && a[k]==b[k]) { fixedPoint=true;break; }
                if (!fixedPoint) return plan;
            }
            while (i<m && j<n)
            {
                token.ThrowIfCancellationRequested();
                if (a[i]==b[j]) { i++;j++;continue; }
                int delta=n-j-(m-i),best=0,skip=0;
                for (int k=1;k<=65;k++)
                {
                    int d=k==65 ? Math.Abs(delta) : k;
                    if (k==65 && d<=64) break;
                    if (k<65 && i+d>=m && j+d>=n) break;
                    int add=Run(a,i,b,j+d,m,n);
                    int del=Run(a,i+d,b,j,m,n);
                    if (add>0 && (d==delta || add>=2) && add>best) { best=add;skip=d; }
                    if (del>0 && (-d==delta || del>=2) && del>best) { best=del;skip=-d; }
                    if (best==5) break;
                }
                if (skip>0) { plan.Left.Insert(i,skip);j+=skip; }
                else if (skip<0) { plan.Right.Insert(j,-skip);i-=skip; }
                else { i++;j++; }
            }
            if (j<n) plan.Left.Insert(i,n-j);
            if (i<m) plan.Right.Insert(j,m-i);
            plan.Length=a.Length+plan.Left.Extra;
            return plan;
        }
    }
}
