using System;
using System.Collections.Generic;
using System.Threading;

namespace OfficeDiff
{
    internal sealed partial class Alignment
    {
        struct Link
        {
            public int A,B;
            public Link(int a,int b) { A=a;B=b; }
        }

        // Myers' shortest edit path. Save only the reachable diagonals.
        // On a wholesale rewrite, cap both the trace and the work per region.
        internal static bool Myers(int m,int n,Func<int,int,bool> same,Action<int,int> match,
            CancellationToken token,int limit=192)
        {
            if (m==0 || n==0) return true;
            if (Math.Abs(m-n)>limit) return false;
            int max=Math.Min(m+n,limit);
            int[][] trace=new int[max+1][];
            int budget=1500000;
            for (int d=0;d<=max;d++)
            {
                token.ThrowIfCancellationRequested();
                var row=trace[d]=new int[d+1];
                var prev=d==0 ? null : trace[d-1];
                for (int j=0;j<=d;j++)
                {
                    int x=d==0 ? 0 : j==0 || (j<d && prev[j]>prev[j-1]) ? prev[j] : prev[j-1]+1;
                    int y=x-2*j+d;
                    while (x<m && y<n && same(x,y))
                    {
                        if (--budget<=0) return false;
                        x++;y++;
                    }
                    row[j]=x;
                    if (x!=m || y!=n) continue;
                    // Deliver matches in reverse order, without copying the text.
                    for (int k=d;k>=0;k--)
                    {
                        int a=0,b=0;
                        if (k>0)
                        {
                            prev=trace[k-1];
                            bool down=j==0 || (j<k && prev[j]>prev[j-1]);
                            if (!down) j--;
                            a=prev[j];b=a-2*j+k-1;
                        }
                        while (x>a && y>b) match(--x,--y);
                        x=a;y=b;
                    }
                    return true;
                }
            }
            return false;
        }

        sealed class Frequency
        {
            public int Left,Right,First=-1;
        }

        // Patience anchors: find the longest increasing chain of unique
        // pairs. For repetitive regions split on an extended low-frequency
        // match (histogram diff), then re-evaluate uniqueness locally.
        static void Anchors(long[] a,int start,int end,long[] b,int pos,int last,
            List<Link> result,CancellationToken token,int depth)
        {
            token.ThrowIfCancellationRequested();
            while (start<end && pos<last && a[start]==b[pos]) result.Add(new Link(start++,pos++));
            int tail=0;
            while (start<end && pos<last && a[end-1]==b[last-1]) { end--;last--;tail++; }
            if (start<end && pos<last)
            {
                var chain=new List<Link>();
                if (depth<12 && Math.Max(end-start,last-pos)>2)
                {
                    var freq=new Dictionary<long,Frequency>();
                    var next=new int[last-pos];
                    for (int j=last-1;j>=pos;j--)
                    {
                        if (b[j]==0) continue;
                        Frequency f;
                        if (!freq.TryGetValue(b[j],out f)) freq.Add(b[j],f=new Frequency());
                        next[j-pos]=f.First;f.First=j;f.Right++;
                    }
                    for (int i=start;i<end;i++)
                    {
                        Frequency f;
                        if (freq.TryGetValue(a[i],out f)) f.Left++;
                    }
                    var tops=new List<int>();
                    var back=new int[end-start];
                    int rare=9;
                    for (int i=start;i<end;i++)
                    {
                        Frequency f;
                        if (!freq.TryGetValue(a[i],out f)) continue;
                        int frequency=Math.Max(f.Left,f.Right);
                        rare=Math.Min(rare,frequency);
                        if (frequency!=1) continue;
                        int lo=0,hi=tops.Count;
                        while (lo<hi)
                        {
                            int mid=(lo+hi)/2;
                            if (freq[a[tops[mid]]].First<f.First) lo=mid+1; else hi=mid;
                        }
                        back[i-start]=lo==0 ? -1 : tops[lo-1];
                        if (lo==tops.Count) tops.Add(i); else tops[lo]=i;
                    }
                    if (tops.Count>0)
                    {
                        for (int i=tops[tops.Count-1];i>=0;i=back[i-start])
                            chain.Add(new Link(i,freq[a[i]].First));
                        chain.Reverse();
                    }
                    else if (rare<=8)
                    {
                        int best=-1,dist=Int32.MaxValue;
                        Link hit=new Link();
                        for (int i=start;i<end;i++)
                        {
                            Frequency f;
                            if (!freq.TryGetValue(a[i],out f) || Math.Max(f.Left,f.Right)>rare) continue;
                            for (int j=f.First;j>=0;j=next[j-pos])
                            {
                                int run=Run(a,i,b,j,end,last);
                                for (int q=1;q<=4 && i-q>=start && j-q>=pos && a[i-q]==b[j-q];q++) run++;
                                int d=Math.Abs((i-start)-(j-pos));
                                if (run>best || (run==best && d<dist)) { hit=new Link(i,j);best=run;dist=d; }
                            }
                        }
                        chain.Add(hit);
                    }
                }
                if (chain.Count>0)
                {
                    foreach (var p in chain)
                    {
                        Anchors(a,start,p.A,b,pos,p.B,result,token,depth+1);
                        result.Add(p);start=p.A+1;pos=p.B+1;
                    }
                    Anchors(a,start,end,b,pos,last,result,token,depth+1);
                }
                else
                {
                    int at=result.Count;
                    Myers(end-start,last-pos,(i,j)=>a[start+i]==b[pos+j],
                        (i,j)=>result.Add(new Link(start+i,pos+j)),token);
                    result.Reverse(at,result.Count-at);
                }
            }
            for (int i=0;i<tail;i++) result.Add(new Link(end+i,last+i));
        }

        static Dictionary<long,int> Unique(long[] values)
        {
            var d=new Dictionary<long,int>();
            for (int i=0;i<values.Length;i++)
                if (values[i]!=0) d[values[i]]=d.ContainsKey(values[i]) ? -1 : i;
            return d;
        }

        public static Alignment Join(long[] a,long[] b,CancellationToken token,
            bool moves=false,Func<int,int,int> similarity=null,bool protectSeries=false)
        {
            token.ThrowIfCancellationRequested();
            int m=a.Length,n=b.Length;
            if (Math.Max(m,n)>65536) return LargeJoin(a,b,token);
            var plan=new Alignment { Length=m };
            bool fixedPoint=false,identical=m==n;
            for (int i=0;i<Math.Min(m,n);i++)
                if (a[i]!=b[i]) identical=false;
                else if (a[i]!=0) fixedPoint=true;
            if (identical) return plan;
            var anchors=new List<Link>();
            Anchors(a,0,m,b,0,n,anchors,token,0);
            var moved=new Dictionary<int,int>();
            var taken=new HashSet<int>();
            if (moves && anchors.Count>0 && anchors.Count<Math.Min(m,n))
            {
                var left=Unique(a);
                var right=Unique(b);
                foreach (var p in anchors) left.Remove(a[p.A]);
                foreach (var pair in left)
                {
                    int j;
                    if (pair.Value>=0 && right.TryGetValue(pair.Key,out j) && j>=0)
                    {
                        moved.Add(pair.Value,j);taken.Add(j);
                    }
                }
            }
            // Uniformly incremented numeric data should remain a set of
            // value changes. Only permit a complete permutation here.
            if (protectSeries && m==n && !fixedPoint && moved.Count+anchors.Count<m) return plan;
            var permutation=moved.Count==0 ? null : new List<int>();
            var markers=new HashSet<int>();
            int x=0,y=0,logical=0,used=0;
            Action<int,int> emit=(i,j)=>{
                if (i<0) plan.Left.Insert(x,1);
                if (j<0) plan.Right.Insert(used,1); else used++;
                if (permutation!=null) permutation.Add(j);
                logical++;
            };
            anchors.Add(new Link(m,n));
            foreach (var edge in anchors)
            {
                int l=edge.A-x,r=edge.B-y;
                if (moved.Count>0)
                {
                    for(int k=x;k<edge.A;k++) if(moved.ContainsKey(k)) l--;
                    for(int k=y;k<edge.B;k++) if(taken.Contains(k)) r--;
                }
                while (x<edge.A || y<edge.B)
                {
                    int dest;
                    if (x<edge.A && moved.TryGetValue(x,out dest))
                    {
                        markers.Add(logical);emit(x++,dest);continue;
                    }
                    if (y<edge.B && taken.Contains(y)) { y++;continue; }
                    bool skipLeft=r==0,skipRight=l==0;
                    if (l!=r && l>0 && r>0 && similarity!=null)
                    {
                        int score=similarity(x,y);
                        int delta=Math.Min(12,Math.Abs(l-r));
                        for (int k=1;k<=delta;k++)
                        {
                            if (l>r && x+k<edge.A && !moved.ContainsKey(x+k) && similarity(x+k,y)>score+10)
                                skipLeft=true;
                            if (r>l && y+k<edge.B && !taken.Contains(y+k) && similarity(x,y+k)>score+10)
                                skipRight=true;
                        }
                    }
                    if (skipLeft) { emit(x++,-1);l--; }
                    else if (skipRight) { emit(-1,y++);r--; }
                    else { emit(x++,y++);l--;r--; }
                }
                if (x<m) emit(x++,y++);
            }
            if (permutation!=null) plan.Right.Permute(permutation,markers);
            plan.Length=logical;
            return plan;
        }
    }
}
