using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal sealed partial class IndexedSheet
        {
            public Dictionary<int,Dictionary<int,Size>> Merges;
            public Dictionary<int,Size> Merged(Tile tile)
            {
                Dictionary<int,Size> data;
                return Merges!=null && Merges.TryGetValue(TileKey(tile.Col,tile.Row),out data) ? data : null;
            }
            public void Merge(int x,int y,int w,int h)
            {
                if (Merges==null) Merges=new Dictionary<int,Dictionary<int,Size>>();
                int key=TileKey(x,y),slot=(y%Rows)*Columns+(x%Columns);
                Dictionary<int,Size> list;
                if (!Merges.TryGetValue(key,out list)) Merges.Add(key,list=new Dictionary<int,Size>());
                list[slot]=new Size(w,h);
            }
            public void MapMerges()
            {
                if (Merges==null) return;
                var old=Merges;Merges=null;
                foreach (var group in old)
                    foreach (var entry in group.Value)
                    {
                        int x=group.Key%2048*Columns+entry.Key%Columns,y=group.Key/2048*Rows+entry.Key/Columns;
                        int col=ColMap==null ? x : ColMap.Position(x);
                        int row=RowMap==null ? y : RowMap.Position(y);
                        Merge(col,row,entry.Value.Width,entry.Value.Height);
                    }
            }
        }

        void ReadMerges(IndexedSheet index,string path)
        {
            // The merge list is after the entire cell stream. Never expand a
            // giant sheet on the startup path just to inspect its trailer.
            var part=zip.GetEntry(path);
            if (part==null || part.Length>2L*1024*1024) return;
            using (var r=StreamXml(part.Open()))
                while (!r.EOF)
                {
                    stop.ThrowIfCancellationRequested();
                    if (r.NodeType!=XmlNodeType.Element || r.LocalName!="mergeCell" || r["ref"]==null)
                    {
                        if (r.NodeType==XmlNodeType.Element && r.LocalName=="sheetData") r.Skip();
                        else r.Read();
                        continue;
                    }
                    var range=r["ref"].Split(':');
                    r.Read();
                    if (range.Length!=2) continue;
                    var p=Address(range[0]);var q=Address(range[1]);
                    if (p.X<0 || p.Y<0 || q.X<p.X || q.Y<p.Y || q.X>16383 || q.Y>1048575) continue;
                    index.Merge(p.X,p.Y,q.X-p.X+1,q.Y-p.Y+1);
                    index.LastRow=Math.Max(index.LastRow,p.Y);index.LastCol=Math.Max(index.LastCol,p.X);
                }
        }

        static void StructuralMark(PagePair pair,int slot,string topic,string old,string next,Size span)
        {
            if (pair.FlowEdits==null)
            {
                pair.FlowEdits=new List<FlowEdit>();
                pair.Before.PlainCount=pair.Before.Groups.Select(g=>g.Count).ToArray();
                pair.After.PlainCount=pair.After.Groups.Select(g=>g.Count).ToArray();
            }
            pair.FlowEdits.Add(new FlowEdit {Type=2,Structure=true,Topic=topic,Old=old,New=next,
                Left=pair.Before.Formatting.Count,Right=pair.After.Formatting.Count});
            var r=CellRect(slot%Columns,slot/Columns);
            var area=new RectangleF(r.X/(Gutter+Columns*CellWidth),r.Y/(Top+Rows*CellHeight),
                r.Width*Math.Min(span.Width,Columns-slot%Columns)/(Gutter+Columns*CellWidth),
                r.Height*Math.Min(span.Height,Rows-slot/Columns)/(Top+Rows*CellHeight));
            pair.Before.Formatting.Add(area);pair.After.Formatting.Add(area);
        }

        static bool IsMove(Alignment.Map map,int k) { return map!=null && map.Moved(k); }
        static int Actual(Alignment.Map map,int k) { return 1+(map==null ? k : map.Source(k)); }
        internal static bool CompareStructure(Tile a,Tile b,PagePair pair)
        {
            if (a==null || b==null) return false;
            var x=a.Index;var y=b.Index;
            if (a.Col==0 && (x.RowMap!=null || y.RowMap!=null))
                for (int r=a.Row;r<a.Row+Rows;r++)
                    if (IsMove(x.RowMap,r) || IsMove(y.RowMap,r))
                    {
                        if (pair==null) return true;
                        StructuralMark(pair,(r-a.Row)*Columns,"行を移動",Actual(x.RowMap,r).ToString(),
                            Actual(y.RowMap,r).ToString(),new Size(Columns,1));
                    }
            if (a.Row==0 && (x.ColMap!=null || y.ColMap!=null))
                for (int c=a.Col;c<a.Col+Columns;c++)
                    if (IsMove(x.ColMap,c) || IsMove(y.ColMap,c))
                    {
                        if (pair==null) return true;
                        StructuralMark(pair,c-a.Col,"列を移動",Column(Actual(x.ColMap,c)),
                            Column(Actual(y.ColMap,c)),new Size(1,Rows));
                    }
            var left=x.Merged(a);var right=y.Merged(b);
            if (left==null && right==null) return false;
            var slots=new HashSet<int>();
            if (left!=null) slots.UnionWith(left.Keys);
            if (right!=null) slots.UnionWith(right.Keys);
            foreach (int i in slots)
            {
                var u=left!=null && left.ContainsKey(i) ? left[i] : new Size(1,1);
                var v=right!=null && right.ContainsKey(i) ? right[i] : new Size(1,1);
                if (u==v) continue;
                if (pair==null) return true;
                StructuralMark(pair,i,"セル結合",u.Width+"×"+u.Height,v.Width+"×"+v.Height,
                    new Size(Math.Max(u.Width,v.Width),Math.Max(u.Height,v.Height)));
            }
            return pair!=null && pair.FlowEdits!=null;
        }
    }
}
