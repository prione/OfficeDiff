using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OfficeDiff
{
    internal sealed partial class Alignment
    {
        // A shared identifier column survives edits to every other field.
        // Prefer a stable header / identifier to a repeated label or subtotal.
        static int Score(long[] a,long[] b)
        {
            int total=0;
            var left=Unique(a);
            var right=Unique(b);
            foreach (var item in left)
            {
                int j;
                if (item.Value>=0 && right.TryGetValue(item.Key,out j) && j>=0) total++;
            }
            return total;
        }

        public static Alignment Headers(long[][] a,long[][] b,CancellationToken token)
        {
            int m=Math.Min(a[0].Length,b[0].Length);
            int score=0;
            long[] old=null,next=null;
            // Do not compare every pair of rows. A moved or newly prepended
            // header can be matched against the first few possible partners.
            int sample=m>2048 ? 3 : 8;
            for (int i=0;i<Math.Min(sample,a.Length) && score<m;i++)
                for (int j=0;j<Math.Min(sample,b.Length);j++)
                {
                    token.ThrowIfCancellationRequested();
                    int s=Score(a[i],b[j]);
                    if (s>score) { score=s;old=a[i];next=b[j]; }
                    if (score==m) break;
                }
            if (score>=2 && score*2>=m)
                return Join(old,next,token,true,null,true);
            if (a[0].Length==b[0].Length) return new Alignment { Length=a[0].Length };
            return Columns(a,b,token);
        }

        static long[] Signatures(long[][] values,Map own,Map other)
        {
            var keys=new long[values.Length];
            for (int r=0;r<values.Length;r++)
                for (int j=0;j<values[r].Length;j++)
                {
                    int k=own.Position(j);
                    if (other.Source(k)<0 || values[r][j]==0) continue;
                    // Order-independent sum with the common column position
                    // in each term, so column permutations don't affect rows.
                    keys[r]=unchecked(keys[r]+(values[r][j]*16381+1)*(k*1000003L+17));
                }
            return keys;
        }

        public static Alignment Records(long[][] a,long[][] b,Alignment cols,CancellationToken token)
        {
            var left=Signatures(a,cols.Left,cols.Right);
            var right=Signatures(b,cols.Right,cols.Left);
            int m=Math.Min(a.Length,b.Length);
            if (m>=3 && m<=65536)
            {
                int best=Score(left,right);
                for (int i=0;i<Math.Min(cols.Length,16) && best<m;i++)
                {
                    token.ThrowIfCancellationRequested();
                    int x=cols.Left.Source(i),y=cols.Right.Source(i);
                    if (x<0 || y<0) continue;
                    var u=a.Select(r=>r[x]).ToArray();
                    var v=b.Select(r=>r[y]).ToArray();
                    int hits=Score(u,v);
                    if (hits<=best || hits*2<m) continue;
                    // Only substitute unambiguous keys; repeated IDs keep
                    // the full row signature as their tie-breaker.
                    var p=Unique(u);var q=Unique(v);
                    left=Signatures(a,cols.Left,cols.Right);
                    right=Signatures(b,cols.Right,cols.Left);
                    foreach (var entry in p)
                    {
                        int j;
                        if (entry.Value>=0 && q.TryGetValue(entry.Key,out j) && j>=0)
                            left[entry.Value]=right[j]=unchecked(entry.Key*7919+1);
                    }
                    best=hits;
                }
            }
            return Join(left,right,token,true,(i,j)=>{
                int count=0,hits=0;
                for (int k=0;k<Math.Min(cols.Length,64);k++)
                {
                    int x=cols.Left.Source(k),y=cols.Right.Source(k);
                    if (x<0 || y<0 || (a[i][x]==0 && b[j][y]==0)) continue;
                    count++;if (a[i][x]==b[j][y]) hits++;
                }
                return count==0 ? 0 : 100*hits/count;
            },true);
        }
    }
}
