using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace OfficeDiff
{
    sealed class FlowEdit
    {
        public int Type,Left=-1,Right=-1;
        public bool Structure;
        public string Topic,Old,New;
    }

    internal sealed partial class Package
    {
        // IDs are local to a drawing part. Build a one-to-one join once for the
        // sheet, including targets outside the displayed tile and inside groups.
        internal sealed partial class FlowPairs
        {
            readonly FlowSheet before,after;
            readonly Dictionary<FlowNode,FlowNode> forward=new Dictionary<FlowNode,FlowNode>();
            readonly Dictionary<FlowNode,FlowNode> backward=new Dictionary<FlowNode,FlowNode>();
            public readonly HashSet<FlowNode> Reordered=new HashSet<FlowNode>();

            public readonly HashSet<FlowNode> SiblingMoves=new HashSet<FlowNode>();
            public readonly HashSet<FlowNode> DiagramLeaders=new HashSet<FlowNode>();
            public readonly HashSet<SmartDiagram> Reflow=new HashSet<SmartDiagram>();

            public FlowNode Match(FlowNode item)
            {
                FlowNode other;
                return (item.Sheet==before ? forward : backward).TryGetValue(item,out other) ? other : null;
            }

            static Dictionary<string,FlowNode> Unique(IEnumerable<FlowNode> nodes,Func<FlowNode,string> key)
            {
                var index=new Dictionary<string,FlowNode>();
                foreach (var node in nodes)
                {
                    string k=key(node);
                    if (String.IsNullOrEmpty(k)) continue;
                    k=(node.Group ? "g" : node.Connector ? "c" : node.Picture ? "p" : "s")+k;
                    index[k]=index.ContainsKey(k) ? null : node;
                }
                return index;
            }

            void Join(Func<FlowNode,string> key)
            {
                var left=Unique(before.Nodes.Where(n=>!forward.ContainsKey(n) && !InTable(n)),key);
                var right=Unique(after.Nodes.Where(n=>!backward.ContainsKey(n) && !InTable(n)),key);
                foreach (var item in left)
                {
                    FlowNode b;
                    if (item.Value!=null && right.TryGetValue(item.Key,out b) && b!=null)
                    {
                        forward.Add(item.Value,b);
                        backward.Add(b,item.Value);
                    }
                }
            }

            // Compare relative order only among surviving siblings. Inserting
            // the first child shifts every srcOrd without reordering the others.
            void CompareDiagram(SmartDiagram diagram)
            {
                var common=diagram.Members.Where(n=>Match(n)!=null && Match(n).Diagram!=null).ToList();
                if (common.Count==0) return;
                DiagramLeaders.Add(common[0]);
                var other=Match(common[0]).Diagram;
                if (common.Count!=diagram.Members.Count || common.Count!=other.Members.Count || diagram.Style!=other.Style)
                    Reflow.Add(diagram);
                foreach (var group in common.GroupBy(n=>n.SmartParent))
                {
                    var survivors=new List<FlowNode>();
                    foreach (var n in group)
                    {
                        var q=Match(n);
                        if (q.Diagram!=other || (n.SmartParent==null ? q.SmartParent!=null :
                            q.SmartParent==null || Match(n.SmartParent)!=q.SmartParent))
                            Reflow.Add(diagram);
                        else survivors.Add(n);
                    }
                    var oldOrder=survivors.OrderBy(n=>n.SmartOrder).ToArray();
                    var newOrder=survivors.OrderBy(n=>Match(n).SmartOrder).ToArray();
                    for (int k=0;k<oldOrder.Length;k++)
                        if (oldOrder[k]!=newOrder[k])
                        {
                            Reflow.Add(diagram);
                            SiblingMoves.Add(oldOrder[k]);SiblingMoves.Add(Match(oldOrder[k]));
                        }
                }
                if (Reflow.Contains(diagram)) Reflow.Add(other);
                DiagramLeaders.Add(Match(common[0]));
            }

            FlowPairs(FlowSheet a,FlowSheet b)
            {
                before=a; after=b;
                MatchTables();
                if (a.Nodes.Count!=b.Nodes.Count) Join(n=>Diff.WithoutSpaces(n.Text));
                Join(n=>n.Name);
                // Exporters re-number drawing IDs, sometimes reusing another
                // shape's ID. Across formats match content and placement first.
                if (a.Binary==b.Binary) Join(n=>n.Id);
                if (forward.Count<Math.Min(a.Nodes.Count,b.Nodes.Count))
                {
                    Join(n=>Diff.WithoutSpaces(n.Text));
                    Join(n=>n.Kind+":"+Math.Round(n.Bounds.X)+","+Math.Round(n.Bounds.Y));
                    if (a.Binary!=b.Binary)
                        Join(n=>n.Kind+":"+Math.Round(n.Bounds.X/4)+","+Math.Round(n.Bounds.Y/4));
                }
                foreach (var d in a.Nodes.Where(n=>n.Diagram!=null).Select(n=>n.Diagram).Distinct())
                    CompareDiagram(d);
                // An insertion must not mark every following object as reordered.
                // Mark only nodes taking part in an inversion of matched z-order.
                int max=-1,min=Int32.MaxValue;
                for (int i=0;i<a.Nodes.Count;i++)
                {
                    var first=a.Nodes[i];
                    var last=a.Nodes[a.Nodes.Count-1-i];
                    var x=Match(first); var y=Match(last);
                    if (x!=null && !first.Group && !first.Smart && !InTable(first))
                    {
                        if (x.Order<max) { Reordered.Add(first); Reordered.Add(x); }
                        max=Math.Max(max,x.Order);
                    }
                    if (y!=null && !last.Group && !last.Smart && !InTable(last))
                    {
                        if (y.Order>min) { Reordered.Add(last); Reordered.Add(y); }
                        min=Math.Min(min,y.Order);
                    }
                }
            }

            public static FlowPairs Between(FlowSheet a,FlowSheet b)
            {
                if (a==null || b==null) return null;
                var p=a.Pairs;
                if (p!=null && (p.before==b || p.after==b)) return p;
                return a.Pairs=b.Pairs=new FlowPairs(a,b);
            }
        }

        static bool SameTextBox(FlowNode a,FlowNode b)
        {
            var x=a.TextBox;
            var y=b.TextBox;
            return Math.Abs(x.Left-y.Left)<=1.8 && Math.Abs(x.Top-y.Top)<=1.8 &&
                Math.Abs(x.Right-y.Right)<=1.8 && Math.Abs(x.Bottom-y.Bottom)<=1.8;
        }

        static bool SamePosition(FlowNode a,FlowNode b)
        {
            // The same two internal pixels as the image alignment tolerance.
            const double tolerance=(Gutter+Columns*CellWidth)*.002;
            for (int i=0;i<4;i++)
            {
                var x=a.World.Map((i&1)*a.W,(i>>1)*a.H);
                var y=b.World.Map((i&1)*b.W,(i>>1)*b.H);
                if (Math.Abs(x.X-y.X)>tolerance || Math.Abs(x.Y-y.Y)>tolerance) return false;
            }
            return true;
        }

        static RectangleF FlowArea(FlowNode n,Tile tile)
        {
            if (n==null) return RectangleF.Empty;
            var r=n.Bounds;
            if (!tile.PageSize.IsEmpty)
            {
                var size=tile.PageSize;
                r.Intersect(new RectangleF(PointF.Empty,size));
                if (r.IsEmpty) return RectangleF.Empty;
                return new RectangleF(r.X/size.Width,r.Y/size.Height,r.Width/size.Width,r.Height/size.Height);
            }
            r.Offset(-tile.Col*CellWidth,-tile.Row*CellHeight);
            var view=new RectangleF(0,0,Columns*CellWidth,Rows*CellHeight);
            if (!view.IntersectsWith(r)) return RectangleF.Empty;
            if (r.Height<6) r.Height=6;
            if (r.Width<6) r.Width=6;
            r.Intersect(view);
            return new RectangleF((Gutter+r.X)/(Gutter+view.Width),(Top+r.Y)/(Top+view.Height),
                r.Width/(Gutter+view.Width),r.Height/(Top+view.Height));
        }

        static bool SameRuns(FlowNode a,FlowNode b,bool ignore,bool color)
        {
            if (a.Runs==null || b.Runs==null) return true;
            int i=0,j=0;
            foreach (var x in a.Runs)
                foreach (char ch in x.Text)
                {
                    if (ignore && (Char.IsWhiteSpace(ch) || ch==0x200b)) continue;
                    while (i<b.Runs.Count)
                    {
                        var y=b.Runs[i];
                        if (j==y.Text.Length) { i++;j=0;continue; }
                        char next=y.Text[j++];
                        if (ignore && (Char.IsWhiteSpace(next) || next==0x200b)) continue;
                        if (color ? x.Ink.ToArgb()!=y.Ink.ToArgb() : x.Bold!=y.Bold || x.Size!=y.Size) return false;
                        break;
                    }
                }
            return true;
        }

        sealed class FlowCheck
        {
            public FlowPairs Pairs;
            public PagePair Pair;
            public Tile Left,Right;
            public bool Ignore;
            RectangleF oldArea,newArea;
            FlowNode oldShape,newShape;

            bool Add(int type,string topic,string oldText,string newText,bool structure=false)
            {
                if (Pair==null) return true; // The search needs only the first changed attribute.
                Pair.BeginEdits();
                var edit=new FlowEdit { Type=type,Topic=topic,Old=oldText,New=newText,Structure=structure };
                if (!oldArea.IsEmpty)
                {
                    var list=Pair.Before.Groups[type];
                    edit.Left=list.Count;
                    list.Add(oldArea);
                    if (oldShape.Route!=null) Pair.Before.Wires.Add(Tuple.Create(type,edit.Left),oldShape);
                }
                if (!newArea.IsEmpty)
                {
                    var list=Pair.After.Groups[type];
                    edit.Right=list.Count;
                    list.Add(newArea);
                    if (newShape.Route!=null) Pair.After.Wires.Add(Tuple.Create(type,edit.Right),newShape);
                }
                Pair.FlowEdits.Add(edit);
                return false;
            }

            static string LinePrefix(string style)
            {
                int end=style.LastIndexOf('/');
                return end<0 ? style : style.Substring(0,end);
            }

            static string Endpoint(FlowNode target,string id)
            {
                return id==null ? "未接続" : target==null ? "図形 #"+id : target.Label;
            }

            bool Link(FlowNode a,FlowNode b,bool start,ref bool rewired)
            {
                string x=start ? a.Start : a.End, y=start ? b.Start : b.End;
                string p=start ? a.StartSite : a.EndSite,q=start ? b.StartSite : b.EndSite;
                var left=a.Target(x);
                var right=b.Target(y);
                bool same=left!=null && right!=null ? Pairs.Match(left)==right : left==right && x==y;
                if (same && (x==null || p==q)) return false;
                rewired=true;
                string oldName=Endpoint(left,x),newName=Endpoint(right,y);
                if (same)
                {
                    oldName+=" ["+(p??"–")+"]";
                    newName+=" ["+(q??"–")+"]";
                }
                else if (oldName==newName) { oldName+=" #"+x; newName+=" #"+y; }
                return Add(4,(start ? "接続元" : "接続先")+(same ? "の接続点" : ""),oldName,newName);
            }

            public bool Compare(FlowNode a,FlowNode b)
            {
                if (a!=null) a.Materialize();
                if (b!=null) b.Materialize();
                oldShape=a;newShape=b;
                oldArea=FlowArea(a,Left);
                newArea=FlowArea(b,Right);
                if ((a??b).GuideLine) return false;
                if (oldArea.IsEmpty && newArea.IsEmpty) return false;
                if (a==null || b==null)
                {
                    var item=a??b;
                    if (item.Picture) return false; // Bitmap comparison handles image content.
                    string label=item.Connector ? Endpoint(item.Target(item.Start),item.Start)+" → "+
                        Endpoint(item.Target(item.End),item.End) : item.Label;
                    var cell=Pairs.CellName(item);
                    return Add(item.Connector ? 4 : 3,(cell??(item.Connector ? "接続線" : "図形"))+
                        (a==null ? "を追加" : "を削除"),label,label,cell!=null);
                }

                if (a.Picture && b.Picture && (a.FillStyle==null || b.FillStyle==null))
                    return false; // BIFF pictures have no separate shape style. Compare the aligned pixels.
                string movement=Pairs.Movement(a);
                if (movement!=null && Add(3,movement.Trim(),a.Label,b.Label,true)) return true;
                if (a.CellSpan!=b.CellSpan && Add(3,"セル結合",a.CellSpan??"1×1",b.CellSpan??"1×1",true)) return true;
                bool rewired=false;
                bool smart=a.Diagram!=null && b.Diagram!=null;
                bool leader=smart && Pairs.DiagramLeaders.Contains(a);
                bool rearranged=smart && Pairs.Reflow.Contains(a.Diagram);
                bool layoutChange=smart && a.Diagram.Style!=b.Diagram.Style;
                if (smart)
                {
                    bool sameParent=a.SmartParent==null ? b.SmartParent==null :
                        b.SmartParent!=null && Pairs.Match(a.SmartParent)==b.SmartParent;
                    if (!sameParent && Add(4,"SmartArt 親の変更（"+a.Label+"）",
                        a.SmartParent==null ? "最上位" : a.SmartParent.Label,
                        b.SmartParent==null ? "最上位" : b.SmartParent.Label)) return true;
                    if (a.Relations!=null || b.Relations!=null)
                    {
                        var left=a.Relations??new List<FlowNode>();
                        var right=b.Relations??new List<FlowNode>();
                        if (!new HashSet<FlowNode>(left.Select(Pairs.Match)).SetEquals(right) &&
                            Add(4,"SmartArt 接続（"+a.Label+"）",String.Join("・",left.Select(t=>t.Label)),
                                String.Join("・",right.Select(t=>t.Label)))) return true;
                    }
                }
                // A Visio connection can be attached to an ordinary polyline.
                // Keep its shape identity even when both endpoints detach.
                bool linked=a.Connector || (a.Sheet.Binary==b.Sheet.Binary &&
                    (a.Start!=null || b.Start!=null || a.End!=null || b.End!=null));
                if (linked && (Link(a,b,true,ref rewired) || Link(a,b,false,ref rewired))) return true;
                string x=Ignore ? Diff.WithoutSpaces(a.Text) : a.Text;
                string y=Ignore ? Diff.WithoutSpaces(b.Text) : b.Text;
                if (x!=y)
                {
                    if (Add(0,a.Smart ? "SmartArt" : Pairs.CellName(a)??"図形内",a.Text,b.Text)) return true;
                    // A uniformly colored caption can change both text and ink.
                    if (x.Length>0 && y.Length>0 && a.Runs!=null && b.Runs!=null &&
                        a.Runs.Count==1 && b.Runs.Count==1 && a.Runs[0].Ink.ToArgb()!=b.Runs[0].Ink.ToArgb() &&
                        Add(1,a.Smart ? "SmartArt" : Pairs.CellName(a)??"図形内",a.Label,b.Label)) return true;
                }
                else if (x.Length>0 && !SameRuns(a,b,Ignore,true) && Add(1,a.Smart ? "SmartArt" : Pairs.CellName(a)??"図形内",a.Label,b.Label)) return true;
                var reasons=new List<string>();
                if (smart && Pairs.SiblingMoves.Contains(a)) reasons.Add("SmartArt 順序");
                if (leader && layoutChange) reasons.Add("SmartArt レイアウト・スタイル");
                if (leader && !SamePosition(a.Diagram.Frame,b.Diagram.Frame)) reasons.Add("SmartArt 位置・サイズ");
                bool automatic=smart && a.Generated && b.Generated && a.ModelKind==null && b.ModelKind==null;
                if ((!automatic || !layoutChange) && (a.Kind!=b.Kind || !SameContours(a,b)))
                    reasons.Add(a.Connector ? "線の経路" : "形状");
                if (a.Head!=b.Head || a.Tail!=b.Tail) reasons.Add("矢印");
                if (a.Stroke.ToArgb()!=b.Stroke.ToArgb()) reasons.Add("線色");
                if (a.Stroke.A>0 && b.Stroke.A>0)
                {
                    if (Math.Abs(a.Weight-b.Weight)>(a.Sheet.Binary!=b.Sheet.Binary ? .05f : 0)) reasons.Add("線幅");
                    // The binary readers do not preserve the line join. Keep
                    // dash, compound and cap comparisons across file formats.
                    bool style=a.LineStyle!=b.LineStyle;
                    if (style && a.Sheet.Binary!=b.Sheet.Binary && a.LineStyle!=null && b.LineStyle!=null)
                        style=LinePrefix(a.LineStyle)!=LinePrefix(b.LineStyle);
                    if (a.Dash!=b.Dash || style) reasons.Add("線種");
                }
                if ((a.Fill.ToArgb()!=b.Fill.ToArgb() || a.FillStyle!=b.FillStyle) &&
                    !(rearranged && a.AutoFill && b.AutoFill) && !Pairs.AutomaticBand(a)) reasons.Add("塗りつぶし");
                if (a.Angle!=b.Angle) reasons.Add("回転");
                if (a.FlipX!=b.FlipX || a.FlipY!=b.FlipY) reasons.Add("反転");
                if (Pairs.Reordered.Contains(a)) reasons.Add("重なり順");
                if (x==y && x.Length>0 && (!SameRuns(a,b,Ignore,false) || a.Vertical!=b.Vertical || a.Horizontal!=b.Horizontal || !SameTextBox(a,b)))
                    reasons.Add("文字書式");
                // Keep frame moves and explicit adjustments, suppress only
                // derived node coordinates when a diagram reflows.
                if (!rewired && a.CellSpan==b.CellSpan && !Pairs.TableShift(a) && !a.Picture && a.Angle==b.Angle && a.FlipX==b.FlipX && a.FlipY==b.FlipY &&
                    (!smart || a.Manual!=b.Manual || (!rearranged && SamePosition(a.Diagram.Frame,b.Diagram.Frame))) &&
                    !SamePosition(a,b)) reasons.Add("位置・サイズ");
                return reasons.Count>0 && Add(3,String.Join("・",reasons),a.Label,b.Label);
            }
        }

        internal static bool CompareFlow(Tile first,Tile second,bool ignore,PagePair pair)
        {
            if (first.Drawings==null && second.Drawings==null) return false;
            var pairs=FlowPairs.Between(first.Index.Flow,second.Index.Flow);
            var check=new FlowCheck { Left=first,Right=second,Ignore=ignore,Pair=pair,Pairs=pairs };
            if (first.Drawings!=null)
                foreach (var d in first.Drawings)
                    if (d.Shape!=null && check.Compare(d.Shape,pairs==null ? null : pairs.Match(d.Shape))) return true;
            if (second.Drawings!=null)
                foreach (var d in second.Drawings)
                {
                    if (d.Shape==null) continue;
                    var old=pairs==null ? null : pairs.Match(d.Shape);
                    if (old!=null && !FlowArea(old,first).IsEmpty) continue;
                    if (check.Compare(old,d.Shape)) return true;
                }
            return pair!=null && pair.FlowEdits!=null;
        }
    }
}
