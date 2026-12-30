using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        long[][] GridKeys(IndexedSheet index,CancellationToken token)
        {
            stop=token;
            int width=index.LastCol+1;
            var keys=new long[index.LastRow+1][];
            for(int y=0;y<keys.Length;y++) keys[y]=new long[width];
            for(int row=0;row<keys.Length;row+=Rows)
                for(int col=0;col<width;col+=Columns)
                {
                    token.ThrowIfCancellationRequested();
                    var data=ReadRaw(index,col,row);
                    for(int i=0;i<data.Length;i++)
                    {
                        var c=data[i];
                        int x=col+i%Columns,y=row+i/Columns;
                        if (c==null || x>=width || y>=keys.Length) continue;
                        keys[y][x]=Alignment.Key(0,c.Formula==null ? c.Value : FormulaKey(c.Formula,null,null,y,x));
                    }
                }
            return keys;
        }

        long[][] ColumnSample(IndexedSheet sheet,CancellationToken token)
        {
            stop=token;
            var result=new List<long[]>();
            int width=sheet.LastCol+1;
            // Sample non-empty rows in one pass even for very wide OOXML.
            for (int row=0;row<=Math.Min(sheet.LastRow,255) && result.Count<8;row+=Rows)
            {
                var keys=new long[Rows][];
                for (int c=0;c<width;c+=Columns)
                {
                    using (var r=sheet.Range(c,row))
                    {
                        int current=row-1,last=-1;
                        while (r.Read())
                        {
                            if (r.NodeType!=System.Xml.XmlNodeType.Element) continue;
                            if (r.LocalName=="row")
                            {
                                current=r["r"]==null ? current+1 : Int32.Parse(r["r"])-1;
                                last=-1;
                            }
                            if (r.LocalName!="c") continue;
                            token.ThrowIfCancellationRequested();
                            var pos=r["r"]==null ? new Point(last+1,current) : Address(r["r"]);
                            last=pos.X;
                            int y=pos.Y-row;
                            string type=r["t"],text="",formula=null;
                            int depth=r.Depth;
                            if (!r.IsEmptyElement)
                                while (r.Read() && r.Depth>depth)
                                {
                                    if (r.NodeType!=System.Xml.XmlNodeType.Element) continue;
                                    if (r.LocalName=="v") text=r.ReadString();
                                    else if (r.LocalName=="is") text=RichString(r);
                                    else if (r.LocalName=="f") formula=r.ReadString();
                                }
                            if (y<0 || y>=Rows || last<0 || last>=width) continue;
                            if (type=="s" && text!="") text=SharedAt(Int32.Parse(text));
                            if (!String.IsNullOrEmpty(formula)) text=FormulaKey(formula,null,null,pos.Y,last);
                            if (text=="") continue;
                            if (keys[y]==null) keys[y]=new long[width];
                            keys[y][last]=Alignment.Key(0,text);
                        }
                    }
                    if (sheet.Store!=null) break;
                }
                foreach (var key in keys) if (key!=null && result.Count<8) result.Add(key);
            }
            if (result.Count==0) result.Add(new long[width]);
            return result.ToArray();
        }

        long[] RowKeys(IndexedSheet sheet,Alignment.Map own,Alignment.Map other,CancellationToken token)
        {
            stop=token;
            var result=new long[sheet.LastRow+1];
            for (int row=0;row<result.Length;row+=Rows)
            {
                token.ThrowIfCancellationRequested();
                int end=Math.Min(Rows,result.Length-row);
                // Many sheets repeat a category in column A. Use the first
                // occupied logical group of columns, on both sides of a gap.
                var limit=new int[end];
                for (int col=0;col<=sheet.LastCol;col+=Columns)
                {
                    var cells=ReadRaw(sheet,col,row);
                    bool complete=true;
                    for (int y=0;y<end;y++)
                    {
                        if (limit[y]!=0 && col>=limit[y]) continue;
                        for (int x=0;x<Columns;x++)
                        {
                            var cell=cells[y*Columns+x];
                            if (cell==null) continue;
                            int slot=own==null ? col+x : own.Position(col+x);
                            if (limit[y]!=0 && slot>=limit[y]) break;
                            if (other!=null && other.Source(slot)<0) continue;
                            string value=cell.Formula==null ? cell.Value : FormulaKey(cell.Formula,null,null,row+y,col+x);
                            long part=Alignment.Key(0,value);
                            if (part==0) continue;
                            if (limit[y]==0) limit[y]=(slot/Columns+1)*Columns;
                            result[row+y]=unchecked(result[row+y]*1000003+part*16381+slot);
                        }
                        if (limit[y]==0 || limit[y]>col+Columns) complete=false;
                    }
                    if (complete) break;
                }
            }
            return result;
        }

        // Skip quoted strings, structured references, qualified sheet names
        // and function names like LOG10. Leave the displayed formula intact.
        static class References
        {
            internal static readonly Regex A1=new Regex(
                @"""(?:""""|[^""])*""|'(?:''|[^'])*'|\[[^\]]*\]|(?<![\w.!$])(\$?)([A-Za-z]{1,3})(\$?)([1-9]\d{0,6})(?![\w.(])",
                RegexOptions.CultureInvariant);
        }
        static string FormulaKey(string formula,Alignment.Map rows,Alignment.Map cols,int y=-1,int x=-1)
        {
            if (formula==null) return null;
            return References.A1.Replace(formula,m=>{
                if (!m.Groups[4].Success) return m.Value;
                int r=Int32.Parse(m.Groups[4].Value,CultureInfo.InvariantCulture)-1;
                int c=Address(m.Groups[2].Value.ToUpperInvariant()+"1").X;
                if (r>=1048576 || c<0 || c>=16384) return m.Value;
                if (y>=0) return "["+(c-x)+","+(r-y)+"]";
                return m.Groups[1].Value+Column((cols==null ? c : cols.Position(c))+1)+
                    m.Groups[3].Value+((rows==null ? r : rows.Position(r))+1).ToString(CultureInfo.InvariantCulture);
            });
        }

        GridCell[] ReadCells(Tile tile)
        {
            var index=tile.Index;
            var rows=index.RowMap;
            var cols=index.ColMap;
            if (rows==null && cols==null) return ReadRaw(index,tile.Col,tile.Row);
            var cells=new GridCell[Rows*Columns];
            int first=0;
            while (first<Columns)
            {
                int col=cols==null ? tile.Col+first : cols.Source(tile.Col+first);
                if (col<0 || col>index.LastCol) { first++;continue; }
                int start=col/Columns*Columns,end=first+1;
                while (end<Columns)
                {
                    int next=cols==null ? tile.Col+end : cols.Source(tile.Col+end);
                    if (next>=0 && (next<start || next>=start+Columns)) break;
                    end++;
                }
                int rowStart=-1;
                GridCell[] source=null;
                for (int y=0;y<Rows;y++)
                {
                    int row=rows==null ? tile.Row+y : rows.Source(tile.Row+y);
                    if (row<0 || row>index.LastRow) continue;
                    if (source==null || row<rowStart || row>=rowStart+Rows)
                    {
                        rowStart=row/Rows*Rows;
                        source=ReadRaw(index,start,rowStart);
                    }
                    for (int x=first;x<end;x++)
                    {
                        int physical=cols==null ? tile.Col+x : cols.Source(tile.Col+x);
                        if (physical<0) continue;
                        var c=source[(row-rowStart)*Columns+physical-start];
                        if (c==null) continue;
                        var area=c.Area;
                        area.Y=(float)(Top+y*CellHeight)/(Top+Rows*CellHeight);
                        area.X=(float)(Gutter+x*CellWidth)/(Gutter+Columns*CellWidth);
                        cells[y*Columns+x]=new GridCell { Look=c.Look,Value=c.Value,Picture=c.Picture,
                            Formula=c.Formula,AlignedFormula=FormulaKey(c.Formula,rows,cols),Color=c.Color,Area=area };
                    }
                }
                first=end;
            }
            return cells;
        }

        sealed class GridGaps
        {
            public Alignment.Map Rows,Cols;
        }

        // Replace only sheets which gained a comparison gap. Keep the actual
        // source row numbers in the gutter and in jump locations.
        void ApplyRowGaps(Dictionary<IndexedSheet,GridGaps> maps)
        {
            if (maps.Count==0) return;
            var result=new List<Tile>();
            foreach (var group in Tiles.GroupBy(t=>t.Index))
            {
                GridGaps map;
                if (!maps.TryGetValue(group.Key,out map)) { result.AddRange(group);continue; }
                var index=group.Key;
                index.RowMap=map.Rows;index.ColMap=map.Cols;
                index.MapMerges();
                int bottom=index.LastRow+(map.Rows==null ? 0 : map.Rows.Extra);
                int right=index.LastCol+(map.Cols==null ? 0 : map.Cols.Extra);
                var art=new Dictionary<int,List<SheetDrawing>>();
                var seen=new HashSet<SheetDrawing>();
                foreach (var tile in group)
                    if (tile.Drawings!=null)
                        foreach (var drawing in tile.Drawings)
                        {
                            if (!seen.Add(drawing)) continue;
                            int row=(int)Math.Floor(drawing.Bounds.Top/CellHeight);
                            int col=(int)Math.Floor(drawing.Bounds.Left/CellWidth);
                            float offset=map.Rows==null ? 0 : (map.Rows.Position(row)-row)*CellHeight;
                            float dx=map.Cols==null ? 0 : (map.Cols.Position(col)-col)*CellWidth;
                            drawing.Bounds.Offset(dx,offset);
                            if (drawing.Shape!=null)
                            {
                                drawing.Shape.Bounds.Offset(dx,offset);
                                drawing.Shape.World.X+=dx;
                                drawing.Shape.World.Y+=offset;
                            }
                            Place(art,drawing,ref right,ref bottom);
                        }
                BuildTiles(result,group.First().Sheet,index,art,right,bottom);
            }
            ApplyTiles(result);
        }

        internal bool PairRows(Package other,CancellationToken token,bool preview)
        {
            var a=new Dictionary<IndexedSheet,GridGaps>();
            var b=new Dictionary<IndexedSheet,GridGaps>();
            // Tiles for each sheet are contiguous. No per-tile dictionary or
            // row scan for equal-sized large sheets.
            var lookup=new Dictionary<string,IndexedSheet>();
            IndexedSheet last=null;
            foreach (var tile in other.Tiles)
                if (tile.Index!=last) lookup[tile.Sheet]=last=tile.Index;
            last=null;
            foreach (var tile in Tiles)
            {
                if (tile.Index==last) continue;
                var x=last=tile.Index;
                IndexedSheet y;
                if (!lookup.TryGetValue(tile.Sheet,out y)) continue;
                int rows=Math.Max(x.LastRow,y.LastRow)+1,cols=Math.Max(x.LastCol,y.LastCol)+1;
                // Sparse extreme addresses are not a million inserted rows.
                if ((long)((rows+Rows-1)/Rows)*((cols+Columns-1)/Columns)>100000) continue;
                bool small=(rows>=2 || cols>=2) && (long)rows*cols<=8192;
                bool checkRows=x.LastRow!=y.LastRow || small;
                bool checkCols=x.LastCol!=y.LastCol;
                if (preview && ((x.Store!=null && !x.Store.HasDimension) ||
                    (y.Store!=null && !y.Store.HasDimension))) return true;
                if (!checkRows && !checkCols) continue;
                if (preview) return true;
                Alignment columns=null,lines=null;
                if (small)
                {
                    long[][] old=null,next=null;
                    Parallel.Invoke(new ParallelOptions { CancellationToken=token },
                        ()=>old=GridKeys(x,token),()=>next=other.GridKeys(y,token));
                    columns=Alignment.Headers(old,next,token);
                    lines=Alignment.Records(old,next,columns,token);
                }
                else if (checkCols)
                {
                    var old=ColumnSample(x,token);
                    var next=other.ColumnSample(y,token);
                    columns=Alignment.Headers(old,next,token);
                }
                if (checkRows && !small)
                {
                    long[] l=null,r=null;
                    Parallel.Invoke(new ParallelOptions { CancellationToken=token },
                        ()=>l=RowKeys(x,columns==null ? null : columns.Left,columns==null ? null : columns.Right,token),
                        ()=>r=other.RowKeys(y,columns==null ? null : columns.Right,columns==null ? null : columns.Left,token));
                    lines=Alignment.Join(l,r,token,true,null,true);
                }
                if ((lines==null || !lines.Shifted) && (columns==null || !columns.Shifted)) continue;
                int height=lines==null ? rows : lines.Length,width=columns==null ? cols : columns.Length;
                if (height>1048576 || width>16384 || (long)((height+Rows-1)/Rows)*((width+Columns-1)/Columns)>100000) continue;
                var left=new GridGaps();
                var right=new GridGaps();
                if (lines!=null && lines.Left.Shifted) left.Rows=lines.Left;
                if (lines!=null && lines.Right.Shifted) right.Rows=lines.Right;
                if (columns!=null && columns.Left.Shifted) left.Cols=columns.Left;
                if (columns!=null && columns.Right.Shifted) right.Cols=columns.Right;
                if (left.Rows!=null || left.Cols!=null) a.Add(x,left);
                if (right.Rows!=null || right.Cols!=null) b.Add(y,right);
            }
            token.ThrowIfCancellationRequested();
            ApplyRowGaps(a);
            other.ApplyRowGaps(b);
            return false;
        }
    }
}
