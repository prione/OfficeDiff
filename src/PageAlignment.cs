using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        readonly List<string> pageIds=new List<string>();
        readonly List<Func<long>> pageContent=new List<Func<long>>();
        void PageIdentity(string id,string path)
        {
            pageIds.Add(id);
            pageContent.Add(()=> {
                long text=0,art=0;
                using (var r=Reader(path))
                    while (r.Read())
                    {
                        stop.ThrowIfCancellationRequested();
                        if (r.NodeType!=XmlNodeType.Element) continue;
                        if (r.LocalName=="t" || r.LocalName=="Text")
                        {
                            using (var sub=r.ReadSubtree())
                                while (sub.Read()) if (sub.NodeType==XmlNodeType.Text) text=Alignment.Key(text,sub.Value);
                        }
                        else if (r.LocalName=="prstGeom") art=Alignment.Key(art,r["prst"]);
                        else if (r.LocalName=="Cell") art=Alignment.Key(art,r["V"]);
                        else if (r.LocalName=="cNvPr") art=Alignment.Key(art,r["name"]);
                    }
                return text!=0 ? text : art;
            });
        }

        internal Alignment PairPages(Package other,CancellationToken token)
        {
            if (pageContent.Count==0 || other.pageContent.Count==0 ||
                (PageCount==1 && other.PageCount==1)) return null;
            stop=other.stop=token;
            if (pageIds.Count==PageCount && other.pageIds.Count==other.PageCount &&
                pageIds.All(x=>x!=null) && other.pageIds.All(x=>x!=null))
            {
                if (pageIds.SequenceEqual(other.pageIds)) return null;
                // A surviving ID after a different ID identifies an interior
                // insertion. Do not open any slide parts on this fast path.
                int first=0,min=Math.Min(PageCount,other.PageCount);
                while (first<min && pageIds[first]==other.pageIds[first]) first++;
                if (first<min && pageIds.Skip(first).Intersect(other.pageIds.Skip(first)).Any())
                {
                    var ids=Alignment.Join(pageIds.Select(x=>Alignment.Key(1,x)).ToArray(),
                        other.pageIds.Select(x=>Alignment.Key(1,x)).ToArray(),token);
                    if (ids.Shifted) return ids;
                }
            }
            // Old formats and exporters that renumber pages need content
            // anchors. Read text/geometry only, never render thumbnails.
            return Alignment.Join(pageContent.Select(f=>f()).ToArray(),other.pageContent.Select(f=>f()).ToArray(),token);
        }

        static void SelectRepresentations(XElement root,bool word)
        {
            // Select exactly one branch. The fallback often repeats the
            // entire caption, and must never become another body paragraph.
            foreach (var alt in root.Descendants().Where(e=>e.Name.LocalName=="AlternateContent").Reverse().ToList())
            {
                var selected=alt.Elements().FirstOrDefault(e=>e.Name.LocalName=="Choice" &&
                    (word ? Find(e,"wsp")!=null || Find(e,"relIds")!=null || Find(e,"pic")!=null || Find(e,"custGeom")!=null
                          : e.Descendants().Any(x=>ArtElement(x) || x.Name.LocalName=="tbl")))
                    ?? Child(alt,"Fallback") ?? Child(alt,"Choice");
                if (selected!=null) alt.ReplaceWith(selected.Elements().ToArray());
            }
        }

        XElement wordRoot;
        List<XElement> wordBlocks;
        void PrepareWord()
        {
            wordRoot=Part(WordBody);
            SelectRepresentations(wordRoot,true);
            wordBlocks=wordRoot.Descendants().Where(e=>(e.Name.LocalName=="p" || e.Name.LocalName=="tbl") &&
                e.Name.Namespace==wordRoot.Name.Namespace &&
                !e.Ancestors().Any(z=>z.Name.LocalName=="del" || z.Name.LocalName=="tbl" || z.Name.LocalName=="txbxContent")).ToList();
        }

        long[] WordKeys()
        {
            var keys=new long[wordBlocks.Count];
            for (int i=0;i<wordBlocks.Count;i++)
            {
                stop.ThrowIfCancellationRequested();
                var block=wordBlocks[i];
                var style=Attr(Child(Child(block,"pPr"),"pStyle"),"val");
                if (block.Name.LocalName=="tbl") keys[i]=-1;
                else if (style!=null && style.StartsWith("Heading")) keys[i]=Alignment.Key(-2,style);
                foreach (var t in block.Descendants())
                    if (t.Name.LocalName=="t") keys[i]=Alignment.Key(keys[i],t.Value);
            }
            return keys;
        }

        static void TrimCommon(List<Line> first,List<Line> second,bool reverse)
        {
            int i=0,j=0;
            while (i<first.Count && j<second.Count)
            {
                var a=first[reverse ? first.Count-i-1 : i];
                var b=second[reverse ? second.Count-j-1 : j];
                if (a.SkipStart+a.SkipEnd>=a.Text.Length) { i++;continue; }
                if (b.SkipStart+b.SkipEnd>=b.Text.Length) { j++;continue; }
                int x=reverse ? a.Text.Length-1-a.SkipEnd : a.SkipStart;
                int y=reverse ? b.Text.Length-1-b.SkipEnd : b.SkipStart;
                if (a.Text[x]!=b.Text[y] || a.Color.ToArgb()!=b.Color.ToArgb()) break;
                if (reverse) { a.SkipEnd++;b.SkipEnd++; }
                else { a.SkipStart++;b.SkipStart++; }
            }
        }

        static int Similarity(XElement p,XElement q)
        {
            if (p.Name.LocalName!=q.Name.LocalName) return -100;
            if (p.Name.LocalName=="tbl") return 100;
            var a=Diff.WithoutSpaces(p.Value);var b=Diff.WithoutSpaces(q.Value);
            int i=0,j=0,n=Math.Min(a.Length,b.Length);
            while (i<n && a[i]==b[i]) i++;
            while (j<n-i && a[a.Length-1-j]==b[b.Length-1-j]) j++;
            return n==0 ? 0 : (i+j)*100/n;
        }

        // Align only auto-positioned pictures at the same logical text
        // offset. The presentation surface keeps its actual coordinates.
        static void AlignInlinePictures(WordCursor a,WordCursor b,XElement left,XElement right)
        {
            if (a.Inline.Count==0 || a.Inline.Count!=b.Inline.Count ||
                !XNode.DeepEquals(Child(left,"pPr"),Child(right,"pPr"))) return;
            int x=0,y=0;
            bool shifted=false;
            for (int i=0;i<a.Inline.Count;i++)
            {
                var u=a.Inline[i];var v=b.Inline[i];
                if (u.Page!=v.Page || u.Rect.Size!=v.Rect.Size) return;
                var before=String.Concat(a.Text.Skip(x).Take(u.Prefix-x).Select(t=>t.Text));
                var after=String.Concat(b.Text.Skip(y).Take(v.Prefix-y).Select(t=>t.Text));
                if (before!=after)
                {
                    if (Diff.WithoutSpaces(before)!=Diff.WithoutSpaces(after)) return;
                    shifted=true;
                }
                if (shifted) v.CompareAt=u.Rect;
                x=u.Prefix;y=v.Prefix;
            }
        }

        internal void PairWord(Package other,CancellationToken token)
        {
            var x=WordKeys();var y=other.WordKeys();
            var plan=Alignment.Join(x,y,token,false,(i,j)=>Similarity(wordBlocks[i],other.wordBlocks[j]));
            var first=new List<XElement>();var second=new List<XElement>();
            var changed=new HashSet<int>();
            for (int k=0;k<plan.Length;k++)
            {
                int i=plan.Left.Source(k),j=plan.Right.Source(k);
                var a=i<0 ? null : wordBlocks[i];var b=j<0 ? null : other.wordBlocks[j];
                bool at=a!=null && a.Name.LocalName=="tbl",bt=b!=null && b.Name.LocalName=="tbl";
                if (at || bt)
                {
                    PairTable(at ? a:null,bt ? b:null,first,second,token);
                    if (at) a=null;
                    if (bt) b=null;
                    if (a==null && b==null) continue;
                }
                if (a==null || b==null || x[i]!=y[j]) changed.Add(first.Count);
                first.Add(a);second.Add(b);
            }
            wordBlocks=first;other.wordBlocks=second;
            int count=first.Count,sequence=0;
            var oldText=new List<Line>();var newText=new List<Line>();
            using (var left=WordSteps(other,count).GetEnumerator())
            using (var right=other.WordSteps(this,count).GetEnumerator())
            {
                int groupStart=0;
                for (int i=0;i<count;i++)
                {
                    if (!left.MoveNext() || !right.MoveNext()) throw new InvalidOperationException();
                    var a=left.Current;var b=right.Current;
                    AlignInlinePictures(a,b,first[i],second[i]);
                    oldText.AddRange(a.Text);newText.AddRange(b.Text);
                    // A split or joined paragraph has a gap next to a modified
                    // block. Compare its complete text across both paragraphs.
                    bool join=changed.Contains(i) && changed.Contains(i+1) && i-groupStart<12 &&
                        (first[i]==null || second[i]==null || first[i+1]==null || second[i+1]==null);
                    if (!join)
                    {
                        CompareBlock(oldText,newText,ref sequence,token);
                        oldText.Clear();newText.Clear();groupStart=i+1;
                    }
                    // Continue the next paragraph at a common vertical position,
                    // even if a replacement took extra lines or a whole page.
                    while (views.Count<other.views.Count) { a.Finish();a.Y=a.Top; }
                    while (other.views.Count<views.Count) { b.Finish();b.Y=b.Top; }
                    float height=Math.Max(a.Y-a.Top,b.Y-b.Top);
                    a.Y=a.Top+height;b.Y=b.Top+height;
                }
                left.MoveNext();right.MoveNext();
            }
            wordRoot=other.wordRoot=null;
            wordBlocks=other.wordBlocks=null;
        }
    }
}
