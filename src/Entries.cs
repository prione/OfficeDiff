using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;


namespace OfficeDiff
{
    sealed class Difference
    {
        public static readonly string[] Labels={"文字・値","文字色","罫線・背景","図形・画像","接続","表の構造"};
        // Keep the overlay group (used by Jump) separate from the user-facing category.
        public bool Structure;
        public int Category { get { return Structure ? Labels.Length-1 : Type; } }
        public int Page,Type,Left,Right;
        public string Location,Detail;
        public RectangleF Area;
        // Rows can be reloaded from the temporary store when navigating.
        public bool SameTarget(Difference other)
        {
            return other!=null && Page==other.Page && Type==other.Type && Left==other.Left && Right==other.Right;
        }
        public bool Matches(string needle)
        {
            return needle=="" || Location.IndexOf(needle,StringComparison.OrdinalIgnoreCase)>=0 ||
                Detail.IndexOf(needle,StringComparison.OrdinalIgnoreCase)>=0 || Labels[Category].Contains(needle);
        }
    }

    sealed partial class RenderSession
    {
        // IDs are local to one page and kind. They reference the exact overlay
        // rectangles the viewer draws, even when just one side has a mark.
        static List<RectangleF>[] Groups(Marks marks)
        {
            return marks.Groups;
        }

        sealed class Descriptions
        {
            readonly PageFrame frame;
            public readonly Dictionary<RectangleF,GridCell> Cells=new Dictionary<RectangleF,GridCell>();

            public Descriptions(PageFrame page)
            {
                frame=page;
                if (frame!=null && frame.Cells!=null)
                    foreach (var c in frame.Cells)
                        if (c!=null) Cells[c.Area]=c;
            }

            public string Read(RectangleF box,int type)
            {
                if (frame==null || type==3) return "";
                GridCell cell;
                if (Cells.TryGetValue(box,out cell)) return Short(cell.Formula??cell.Value);
                var text=new StringBuilder();
                foreach (var glyph in frame.Letters)
                {
                    var area=glyph.Area;
                    if (box.Contains(area.Left+area.Width/2,area.Top+area.Height/2))
                        text.Append((char)glyph.Code);
                    if (text.Length>80) break;
                }
                return Short(text.ToString());
            }

            internal static string Short(string text)
            {
                if (String.IsNullOrEmpty(text)) return "";
                if (text.Length>80) text=text.Substring(0,80)+"…";
                var safe=new StringBuilder();
                for (int i=0;i<text.Length;i++)
                {
                    char c=text[i];
                    if (Char.IsSurrogatePair(text,i)) safe.Append(c).Append(text[++i]);
                    else if (!Char.IsSurrogate(c) && !Char.IsControl(c)) safe.Append(c);
                    else safe.Append(' ');
                }
                return safe.ToString();
            }
        }

        internal List<Difference> Entries(int n,PagePair pair)
        {
            var frame=pair.Left??pair.Right;
            var result=new List<Difference>();
            if (!pair.Changed) return result;
            string prefix=Sheets==null ? (Kind=="PowerPoint" ? "スライド " : "ページ ")+n : Sheets[SheetIndex(n)]+"  ·  ";
            if (pagePlan!=null && pagePlan.Shifted)
            {
                string before=pair.Left==null ? "—" : pair.Left.SourcePage.ToString();
                string after=pair.Right==null ? "—" : pair.Right.SourcePage.ToString();
                prefix=(Kind=="PowerPoint" ? "スライド " : "ページ ")+before+" → "+after;
            }
            Action<int,int,int,RectangleF,string,string,string,bool> add=(kind,lid,rid,area,old,value,topic,structure)=>{
                string detail=old==value ? old : (old=="" ? "空欄" : old)+" → "+(value=="" ? "空欄" : value);
                if (String.IsNullOrEmpty(detail)) detail=kind==3 ? "画像または図形の変更" : "書式の変更";
                if (pair.Left==null || pair.Right==null)
                    detail=(Kind=="PowerPoint" ? "スライド" : Sheets==null ? "ページ" : "範囲")+(pair.Left==null ? "の追加" : "の削除");
                else if (!String.IsNullOrEmpty(topic)) detail=topic+"　"+detail;
                string address=frame.Cells==null ? "" : Package.CellAt(frame,area);
                if (frame.Cells!=null && pair.Left!=null && pair.Right!=null &&
                    (pair.Left.Tile.Index.RowMap!=null || pair.Right.Tile.Index.RowMap!=null ||
                     pair.Left.Tile.Index.ColMap!=null || pair.Right.Tile.Index.ColMap!=null))
                {
                    string after=Package.CellAt(pair.Right,area);
                    if (address=="行" || address=="列") { detail=address+"を追加　"+detail;address=after; }
                    else if (after=="行" || after=="列") detail=after+"を削除　"+detail;
                    else if (address!=after) address+=" → "+after;
                }
                result.Add(new Difference { Page=n,Type=kind,Structure=structure,Left=lid,Right=rid,Area=area,Detail=detail,
                    Location=prefix+address });
            };
            var a=new Descriptions(pair.Left);
            var b=new Descriptions(pair.Right);
            var left=Groups(pair.Before);
            var right=Groups(pair.After);
            if (pair.FlowEdits!=null)
                foreach (var edit in pair.FlowEdits)
                {
                    RectangleF region=edit.Left>=0 ? left[edit.Type][edit.Left] : right[edit.Type][edit.Right];
                    add(edit.Type,edit.Left,edit.Right,region,Descriptions.Short(edit.Old),Descriptions.Short(edit.New),edit.Topic,edit.Structure);
                }
            for (int type=0;type<left.Length;type++)
            {
                var x=left[type];
                var y=right[type];
                if (pair.FlowEdits!=null)
                {
                    x=x.GetRange(0,pair.Before.PlainCount[type]);
                    y=y.GetRange(0,pair.After.PlainCount[type]);
                }
                // Cell insertions and deletions can offset the two mark arrays.
                // Match by actual cell rectangle, never zip adjacent edits together.
                var cells=new Dictionary<RectangleF,int>();
                if (frame.Cells!=null && type!=3)
                    for (int j=0;j<y.Count;j++)
                        if (b.Cells.ContainsKey(y[j]) || a.Cells.ContainsKey(y[j])) cells[y[j]]=j;
                Dictionary<int,Queue<int>> targets=null;
                if (type<2 && (pair.Before.Tags!=null || pair.After.Tags!=null))
                {
                    targets=new Dictionary<int,Queue<int>>();
                    for (int j=0;j<y.Count;j++)
                    {
                        int id=0;
                        if (pair.After.Tags!=null) pair.After.Tags[type].TryGetValue(j,out id);
                        Queue<int> queue;
                        if (!targets.TryGetValue(id,out queue)) targets[id]=queue=new Queue<int>();
                        queue.Enqueue(j);
                    }
                }
                var used=new bool[y.Count];
                for (int i=0;i<x.Count+y.Count;i++)
                {
                    int l=i<x.Count ? i : -1, r=-1;
                    if (l<0)
                    {
                        r=i-x.Count;
                        if (used[r]) continue;
                    }
                    else if (targets!=null)
                    {
                        int id=0;
                        if (pair.Before.Tags!=null) pair.Before.Tags[type].TryGetValue(l,out id);
                        Queue<int> queue;
                        if (targets.TryGetValue(id,out queue) && queue.Count!=0) r=queue.Dequeue();
                    }
                    else if (cells.Count>0 || (type!=3 && a.Cells.ContainsKey(x[l])))
                    {
                        int match;
                        if (cells.TryGetValue(x[l],out match)) r=match;
                        else if (!a.Cells.ContainsKey(x[l]) && l<y.Count && !b.Cells.ContainsKey(y[l])) r=l;
                    }
                    else if (x.Count==y.Count) r=l;
                    if (r>=0) used[r]=true;
                    var region=l>=0 ? x[l] : y[r];
                    string oldText=l<0 ? "" : a.Read(x[l],type);
                    string newText=r<0 ? "" : b.Read(y[r],type);
                    add(type,l,r,region,oldText,newText,null,false);
                }
            }
            result.Sort((p,q)=>{
                int cmp=p.Area.Y.CompareTo(q.Area.Y);
                if (cmp==0) cmp=p.Area.X.CompareTo(q.Area.X);
                return cmp==0 ? p.Type.CompareTo(q.Type) : cmp;
            });
            return result;
        }
    }
}
