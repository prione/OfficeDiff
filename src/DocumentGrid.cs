using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal sealed class DocumentGrid
        {
            public object Source;
            public FlowNode Parent;
            public readonly List<RowLayout> Layout=new List<RowLayout>();
            public readonly List<FlowNode[]> Rows=new List<FlowNode[]>();
            public int Width;
            public long[][] Keys()
            {
                return Rows.Select(row=>{
                    var keys=new long[Width];
                    for (int i=0;i<row.Length;i++) if (row[i]!=null) keys[i]=Alignment.Key(0,row[i].Text);
                    return keys;
                }).ToArray();
            }
        }

        // Preserve each cell's actual box for highlighting. Borders belong to
        // the table, not to the bitmap used for comparing embedded pictures.
        void TableRow(QuickCanvas canvas,Tile art,XElement row,RectangleF area,FlowNode parent=null,int depth=0)
        {
            var sheet=art.Index.Flow;
            if (sheet.Tables==null) sheet.Tables=new List<DocumentGrid>();
            var grid=sheet.Tables.LastOrDefault(t=>t.Source==row.Parent);
            if (grid==null)
            {
                grid=new DocumentGrid { Source=row.Parent,Parent=parent };
                sheet.Tables.Add(grid);
            }
            bool word=Kind=="Word";
            var layout=row.Annotation<RowLayout>();
            var widths=layout.Widths;
            if ((long)widths.Length*(grid.Rows.Count+1)>1000000)
                throw new NotSupportedException("表示範囲の表が大きすぎます。");
            var nodes=new FlowNode[widths.Length];
            grid.Rows.Add(nodes);grid.Layout.Add(layout);
            grid.Width=widths.Length;
            float total=widths.Sum(),x=area.X;
            int column=0;
            foreach (var span in layout.Cells)
            {
                stop.ThrowIfCancellationRequested();
                var cell=span.Element;
                int j=span.Start;
                while (column<j) x+=area.Width*widths[column++]/total;
                float w=0;
                while (column<j+span.Across) w+=area.Width*widths[column++]/total;
                var rect=new RectangleF(x,area.Y,w,area.Height*span.Down);
                Color fill=word ? Ink(Attr(Child(Child(cell,"tcPr"),"shd"),"fill"),Color.White) :
                    DrawingInk(Child(Child(cell,"tcPr"),"solidFill"),Color.White);
                var node=nodes[j]=new FlowNode { Sheet=sheet,Order=sheet.Nodes.Count,Kind="tableCell",
                    Name="表 "+sheet.Tables.Count+"・"+(layout.Number+1)+" 行 "+(j+1)+" 列",Fill=fill,
                    CellSpan=span.Across==1 && span.Down==1 ? null : span.Across+"×"+span.Down,
                    World=Transform2D.ScaleAt(x,rect.Y),W=rect.Width,H=rect.Height,Runs=new List<FlowRun>() };
                Register(node);
                art.Drawings.Add(new SheetDrawing { Shape=node,Bounds=node.Bounds });
                canvas.Box(rect,fill,true,true);
                float pos=x+3,top=area.Y+3;
                foreach (var p in cell.Descendants().Where(e=>e.Name.LocalName=="p" &&
                    e.Ancestors().First(q=>q.Name.LocalName=="tc")==cell))
                {
                    if (node.Runs.Count>0) { node.Runs.Add(new FlowRun {Text="\n"});top+=14;pos=x+3; }
                    var runs=word ? WordRuns(p) : SlideRuns(p);
                    var defaults=word ? null : Child(Child(p,"pPr"),"defRPr");
                    foreach (var r in runs)
                    {
                        var prop=Child(r,"rPr");
                        float pt=word ? Number(Child(prop,"sz"),"val",20)/2 : Number(prop,"sz",1200)/100;
                        var run=new FlowRun { Text=String.Concat(r.Elements().Select(e=>
                            e.Name.LocalName=="t" ? e.Value : e.Name.LocalName=="tab" ? "\t" :
                            e.Name.LocalName=="br" || e.Name.LocalName=="cr" ? "\n" : "")),
                            Size=Math.Min(18,Math.Max(4,pt)),Bold=word ? Bold(prop) : On(prop,"b"),
                            Ink=word ? WordInk(Child(prop,"color"),Color.Black) : SlideInk(prop,defaults) };
                        if (run.Text.Length>0)
                        {
                            node.Runs.Add(run);
                            int first=0;
                            for (int k=0;k<=run.Text.Length && top<rect.Bottom;k++)
                            {
                                if (k<run.Text.Length && run.Text[k]!='\t' && run.Text[k]!='\n') continue;
                                if (k>first) pos+=canvas.Run(run.Text.Substring(first,k-first),pos,top,rect.Right-2,
                                    run.Size,run.Bold,run.Ink,true,Int32.MaxValue);
                                if (k<run.Text.Length)
                                {
                                    if (run.Text[k]=='\n') { top+=14;pos=x+3; }
                                    else pos+=run.Size*2.24f;
                                }
                                first=k+1;
                            }
                        }
                        if (word && (Find(r,"drawing")!=null || Find(r,"pict")!=null)) QuickImage(canvas,WordBody,r,rect);
                    }
                }
                node.Text=String.Concat(node.Runs.Select(r=>r.Text));
                if (word && depth<8)
                {
                    var children=cell.Elements().Where(e=>e.Name.LocalName=="tbl").ToArray();
                    float start=area.Top+(node.Text.Length>0 ? 17 : 2);
                    float room=Math.Max(1,rect.Bottom-start-2)/Math.Max(1,children.Length);
                    foreach (var inner in children)
                    {
                        var rows=LayoutRows(inner,true);
                        float rh=room/Math.Max(1,rows.Length);
                        foreach (var sub in rows)
                        {
                            TableRow(canvas,art,sub,new RectangleF(rect.X+2,start,Math.Max(1,rect.Width-4),rh),node,depth+1);
                            start+=rh;
                        }
                    }
                }
                x=rect.Right;
            }
        }

        void SlideTable(QuickCanvas canvas,Tile art,XElement table,RectangleF area)
        {
            var rows=LayoutRows(table,false);
            float total=rows.Sum(r=>Math.Max(1,Number(r,"h",1))),y=area.Y;
            foreach (var row in rows)
            {
                float h=area.Height*Math.Max(1,Number(row,"h",1))/total;
                TableRow(canvas,art,row,new RectangleF(area.X,y,area.Width,h));
                y+=h;
            }
        }

        internal sealed partial class FlowPairs
        {
            readonly Dictionary<FlowNode,string> cells=new Dictionary<FlowNode,string>();
            internal bool InTable(FlowNode n) { return cells.Count!=0 && cells.ContainsKey(n); }
            internal string CellName(FlowNode n) { return InTable(n) ? cells[n] : null; }
            readonly HashSet<FlowNode> movedCells=new HashSet<FlowNode>();
            internal bool TableShift(FlowNode n) { return movedCells.Contains(n); }

            readonly HashSet<FlowNode> banded=new HashSet<FlowNode>();
            internal bool AutomaticBand(FlowNode n) { return banded.Contains(n); }

            // Old slide files may contain a solid color per cell for the
            // alternating row style. Require both complete cycles and the
            // same palette in both tables. A manual exception still differs.
            static int[] Bands(DocumentGrid g)
            {
                if (g.Rows.Count<5 || g.Width<2) return null;
                var colors=new int[2];
                for (int i=1;i<g.Rows.Count;i++)
                {
                    var row=g.Rows[i];
                    if (row.Length!=g.Width || row[0]==null) return null;
                    if (i<3) colors[i%2]=row[0].Fill.ToArgb();
                    foreach (var cell in row)
                        if (cell==null || cell.FillStyle!=null || cell.Fill.ToArgb()!=colors[i%2]) return null;
                }
                return colors[0]!=colors[1] ? colors : null;
            }

            readonly Dictionary<FlowNode,string> movement=new Dictionary<FlowNode,string>();
            public string Movement(FlowNode n)
            {
                string text;
                return movement.TryGetValue(n,out text) ? text : null;
            }
            void Move(FlowNode a,FlowNode b,string axis,int x,int y)
            {
                movement[a]=(Movement(a)??"")+axis+"を移動 "+(x+1)+" → "+(y+1)+" ";
                movement[b]=(Movement(b)??"")+axis+"を移動 "+(y+1)+" → "+(x+1)+" ";
            }

            static FlowNode Cell(DocumentGrid table,int row,int col)
            {
                return row<0 || col<0 || row>=table.Rows.Count || col>=table.Rows[row].Length ? null : table.Rows[row][col];
            }

            void MatchGrid(DocumentGrid a,DocumentGrid b,bool inferred)
            {
                if (a==null || b==null || a.Width==0 || b.Width==0) return;
                if ((long)a.Width*a.Rows.Count>1000000 || (long)b.Width*b.Rows.Count>1000000) return;
                bool prepared=a.Layout.Count>0 && a.Layout[0].Pair!=null && a.Layout[0].Columns!=null &&
                    b.Layout.Count>0 && a.Layout[0].Pair==b.Layout[0].Pair;
                Alignment rows;
                Alignment.Map ac,bc;
                if (prepared)
                {
                    ac=a.Layout[0].Columns;bc=b.Layout[0].Columns;
                    rows=Alignment.Join(a.Layout.Select(r=>1L+r.Slot).ToArray(),
                        b.Layout.Select(r=>1L+r.Slot).ToArray(),CancellationToken.None);
                }
                else
                {
                    var x=a.Keys();var y=b.Keys();
                    var cols=Alignment.Headers(x,y,CancellationToken.None);
                    ac=cols.Left;bc=cols.Right;
                    rows=Alignment.Records(x,y,cols,CancellationToken.None);
                }
                bool resize=rows.Shifted || ac.Shifted || bc.Shifted ||
                    (prepared && (a.Layout[0].Rows.Shifted || b.Layout[0].Rows.Shifted));
                if (inferred && !resize) return;
                bool stripes=false;
                if (!inferred && resize)
                {
                    var first=Bands(a);
                    var second=Bands(b);
                    stripes=first!=null && second!=null && first.SequenceEqual(second);
                }
                int height=rows.Length,width=a.Width+ac.Extra;
                if (inferred)
                {
                    int hits=0,common=0;
                    for (int i=0;i<height;i++)
                        for (int j=0;j<width;j++)
                        {
                            var l=Cell(a,rows.Left.Source(i),ac.Source(j));
                            var r=Cell(b,rows.Right.Source(i),bc.Source(j));
                            if (l==null || r==null) continue;
                            common++;
                            if (l.Text.Length>0 && Diff.WithoutSpaces(l.Text)==Diff.WithoutSpaces(r.Text)) hits++;
                        }
                    if (hits<3 || hits*2<common) return;
                }
                var announced=new HashSet<int>();
                for (int i=0;i<height;i++)
                {
                    int li=rows.Left.Source(i),ri=rows.Right.Source(i);
                    bool moved=rows.Right.Moved(i);
                    if (prepared && li>=0 && ri>=0)
                        moved=a.Layout[li].Rows.Moved(a.Layout[li].Slot) || b.Layout[ri].Rows.Moved(b.Layout[ri].Slot);
                    for (int j=0;j<width;j++)
                    {
                        int lj=ac.Source(j),rj=bc.Source(j);
                        var l=Cell(a,li,lj);
                        var r=Cell(b,ri,rj);
                        string label=li<0 || ri<0 ? "表の行" : lj<0 || rj<0 ? "表の列" : "表のセル";
                        if (l!=null) cells[l]=label;
                        if (r!=null) cells[r]=label;
                        if (l==null || r==null) continue;
                        forward.Add(l,r);backward.Add(r,l);
                        if (moved)
                        {
                            Move(l,r,"行",prepared ? a.Layout[li].Number : li,prepared ? b.Layout[ri].Number : ri);
                            moved=false;
                        }
                        if ((ac.Moved(j) || bc.Moved(j)) && (!prepared || a.Layout[li].Slot==0) && announced.Add(j))
                            Move(l,r,"列",lj,rj);
                        if (resize)
                        {
                            movedCells.Add(l);movedCells.Add(r);
                            if (stripes && li>0 && ri>0 && (li%2)!=(ri%2))
                            {
                                banded.Add(l);banded.Add(r);
                            }
                        }
                    }
                }
            }

            // A Visio table is often a grid of independent text rectangles.
            // Require a complete grid with regular spacing and a majority of
            // matching labels. Ordinary flowchart moves stay significant.
            static bool Regular(float[] coords)
            {
                float pitch=coords[1]-coords[0];
                if (pitch<3) return false;
                for (int i=2;i<coords.Length;i++)
                    if (Math.Abs(coords[i]-coords[i-1]-pitch)>1.8f) return false;
                return true;
            }
            static IEnumerable<DocumentGrid> ShapeGrids(FlowSheet sheet)
            {
                var candidates=sheet.Nodes.Where(n=>!n.Smart && !n.Picture && !n.Connector && !n.Group &&
                    (n.Kind=="polyline" || n.Kind=="rect") && n.Text.Length>0 && n.W>3 && n.H>3);
                foreach (var group in candidates.GroupBy(n=>Tuple.Create(Math.Round(n.W),Math.Round(n.H))))
                {
                    if (group.Count()<4) continue;
                    var rows=group.GroupBy(n=>Math.Round(n.Bounds.Top)).OrderBy(g=>g.Key)
                        .Select(g=>g.OrderBy(n=>n.Bounds.Left).ToArray()).ToArray();
                    if (rows.Length<2 || rows[0].Length<2 || rows.Any(r=>r.Length!=rows[0].Length)) continue;
                    if (!Regular(rows.Select(r=>r[0].Bounds.Top).ToArray()) ||
                        !Regular(rows[0].Select(c=>c.Bounds.Left).ToArray())) continue;
                    if (rows.Any(r=>r.Where((c,j)=>Math.Abs(c.Bounds.Left-rows[0][j].Bounds.Left)>1.8).Any())) continue;
                    var grid=new DocumentGrid { Width=rows[0].Length };
                    grid.Rows.AddRange(rows);
                    yield return grid;
                }
            }
            void MatchTables()
            {
                if (before.Tables!=null || after.Tables!=null)
                {
                    var pending=new List<DocumentGrid>(after.Tables??new List<DocumentGrid>());
                    foreach (var table in (before.Tables??new List<DocumentGrid>()).Concat(pending))
                        foreach (var row in table.Rows)
                            foreach (var n in row) if (n!=null) cells[n]="表の行";
                    foreach (var a in before.Tables??new List<DocumentGrid>())
                    {
                        var target=a.Parent==null ? null : Match(a.Parent);
                        if (a.Parent!=null && target==null) continue;
                        var b=pending.FirstOrDefault(t=>t.Parent==target && t.Layout[0].Pair==a.Layout[0].Pair);
                        if (b!=null) { MatchGrid(a,b,false);pending.Remove(b); }
                    }
                }
                if (!before.Page || !after.Page) return;
                var right=ShapeGrids(after).ToList();
                foreach (var a in ShapeGrids(before))
                {
                    var first=a.Rows[0][0];
                    var b=right.FirstOrDefault(g=>Math.Abs(g.Rows[0][0].W-first.W)<1.8 &&
                        Math.Abs(g.Rows[0][0].H-first.H)<1.8 &&
                        Math.Abs(g.Rows[0][0].Bounds.Left-first.Bounds.Left)<1.8 &&
                        Math.Abs(g.Rows[0][0].Bounds.Top-first.Bounds.Top)<1.8);
                    if (b!=null) { MatchGrid(a,b,true);right.Remove(b); }
                }
            }
        }
    }
}
