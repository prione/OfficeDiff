using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal const int Rows = 32, Columns = 12, CellWidth = 72, CellHeight = 19, Top = 35, Gutter = 42;
        internal sealed class Tile
        {
            public string Sheet;
            public int Row, Col;
            public SizeF PageSize;
            public List<SheetDrawing> Drawings;
            public IndexedSheet Index;
        }
        internal sealed class SheetDrawing
        {
            public string Path;
            public RectangleF Bounds;
            public byte[] Bytes;
            public FlowNode Shape;
        }

        internal readonly List<Tile> Tiles = new List<Tile>();
        internal sealed partial class IndexedSheet
        {
            public FlowSheet Flow;
            public Alignment.Map RowMap,ColMap;
            public int LastRow, LastCol;
            public Func<int,int,XmlReader> Range;
            public SheetRows Store;
        }
        Dictionary<string,IndexedSheet> indexedSheets;
        static int TileKey(int col,int row) { return (row/Rows)*2048+col/Columns; }

        static Point Address(string reference)
        {
            int x = 0, y = 0;
            foreach (char c in reference ?? "")
            {
                if (c >= 'A' && c <= 'Z') x = 26*x+c-'A'+1;
                if (c >= '0' && c <= '9') y = y*10+c-'0';
            }
            return new Point(x-1,y-1);
        }

        static XElement[] Children(XElement root,string key)
        {
            var container = Find(root,key);
            return container == null ? new XElement[0] : container.Elements().ToArray();
        }

        static void Place(Dictionary<int,List<SheetDrawing>> art,SheetDrawing picture,ref int lastCol,ref int lastRow)
        {
            var b=picture.Bounds;
            if (b.Width<=0 || b.Height<=0) return;
            int right=Math.Min(16383,(int)Math.Ceiling(b.Right/CellWidth)-1);
            int bottom=Math.Min(1048575,(int)Math.Ceiling(b.Bottom/CellHeight)-1);
            lastCol=Math.Max(lastCol,right);
            lastRow=Math.Max(lastRow,bottom);
            for (int y=Math.Max(0,(int)b.Top/CellHeight/Rows);y<=bottom/Rows;y++)
                for (int x=Math.Max(0,(int)b.Left/CellWidth/Columns);x<=right/Columns;x++)
                {
                    List<SheetDrawing> items;
                    int key=y*2048+x;
                    if (!art.TryGetValue(key,out items)) art.Add(key,items=new List<SheetDrawing>());
                    if (art.Count>100000 || items.Count>=2048)
                        throw new NotSupportedException("画像・図形の表示範囲が大きすぎます。");
                    items.Add(picture);
                }
        }

        readonly List<Action<List<Tile>>> layouts=new List<Action<List<Tile>>>();
        internal bool PendingRows { get; private set; }
        internal bool PreviewArt { get; private set; }

        void SheetPages(bool preview)
        {
            const string main = "xl/workbook.xml";
            ReadCellPictures();
            ReadStyles();
            foreach (var sheet in Children(Part(main),"sheets"))
            {
                stop.ThrowIfCancellationRequested();
                string path = Resolve(main,Relationship(sheet)), name = Attr(sheet,"name");
                IndexedSheet index;
                if (indexedSheets==null || !indexedSheets.TryGetValue(name,out index))
                {
                    var store=new SheetRows(this,path);
                    rowStores.Add(store);
                    if (!store.HasDimension)
                    {
                        store.Measure(preview);
                        PendingRows |= !store.Complete;
                    }
                    index=new IndexedSheet { Store=store, Range=store.Range, LastRow=store.LastRow, LastCol=store.LastCol };
                }
                ReadMerges(index,path);
                int lastCol=index.LastCol, lastRow=index.LastRow;
                var art=new Dictionary<int,List<SheetDrawing>>();
                LegacyLayer layer;
                if (binaryLayers.TryGetValue(name,out layer))
                {
                    index.Flow=layer.Flow;
                    foreach (var item in layer.Items) Place(art,item,ref lastCol,ref lastRow);
                }
                var parts=Links(path).Values.Where(x=>x.StartsWith("xl/drawings/") && x.EndsWith(".xml")).ToArray();
                bool staged=preview && !IsBinary && parts.Any(x=>zip.GetEntry(x)!=null && zip.GetEntry(x).Length>192*1024);
                if (staged) PreviewArt=true;
                foreach (var item in parts)
                    foreach (var drawing in SheetArt(index,item,staged))
                        Place(art,drawing,ref lastCol,ref lastRow);
                // A preview is a complete, independent graph. Never mutate it
                // while the UI is painting, even when a late anchor overlaps A1.
                layouts.Add(target=>{
                    if (!staged)
                    {
                        BuildTiles(target,name,index,art,lastCol,lastRow);
                        return;
                    }
                    var full=new IndexedSheet { Merges=index.Merges,Store=index.Store,Range=index.Range,LastCol=index.LastCol,LastRow=index.LastRow };
                    var all=new Dictionary<int,List<SheetDrawing>>();
                    int col=full.LastCol,row=full.LastRow;
                    foreach (var item in parts)
                        foreach (var drawing in SheetArt(full,item,false))
                            Place(all,drawing,ref col,ref row);
                    BuildTiles(target,name,full,all,col,row);
                });
                long ranges=(long)(1+lastCol/Columns)*(1+lastRow/Rows);
                if (preview && (staged || ranges>256 || PendingRows))
                {
                    PendingRows=true;
                    AddTile(Tiles,name,index,0,0,art);
                }
                else BuildTiles(Tiles,name,index,art,lastCol,lastRow);
            }
            SetSheetViews();
        }

        void SetSheetViews()
        {
            views.Clear();
            foreach (var tile in Tiles) views.Add(frame=>DrawTile(frame,tile));
        }

        internal List<Tile> PrepareTiles(System.Threading.CancellationToken token,bool finish)
        {
            stop=token;
            if (finish && !PendingRows) return null;
            var result=new List<Tile>();
            foreach (var build in layouts) build(result);
            return result;
        }

        internal void MeasureSheets(System.Threading.CancellationToken token)
        {
            stop=token;
            foreach (var store in rowStores)
                if (!store.HasDimension && !store.Complete) store.Measure(false);
        }

        internal void ApplyTiles(List<Tile> next)
        {
            if (next==null) return;
            Tiles.Clear();
            Tiles.AddRange(next);
            SetSheetViews();
            PendingRows=rowStores.Any(store=>!store.HasDimension && !store.Complete);
        }

        void BuildTiles(List<Tile> target,string name,IndexedSheet index,Dictionary<int,List<SheetDrawing>> art,int lastCol,int lastRow)
        {
            stop.ThrowIfCancellationRequested();
            if (index.Store!=null)
            {
                index.LastCol=Math.Max(index.LastCol,index.Store.LastCol);
                index.LastRow=Math.Max(index.LastRow,index.Store.LastRow);
                lastCol=Math.Max(lastCol,index.LastCol);
                lastRow=Math.Max(lastRow,index.LastRow);
            }
            if (lastCol>16383 || lastRow>1048575) throw new InvalidDataException("セル番地が範囲外です。");
            long total=(long)(1+lastCol/Columns)*(1+lastRow/Rows);
            if (total+target.Count>100000 && index.Store!=null)
            {
                // Avoid allocating millions of empty pages between distant cells.
                if (index.Store.Sparse==null) index.Store.Measure(false);
                var keys=index.Store.Sparse;
                keys.Add(0);
                keys.UnionWith(art.Keys);
                // Blank merged ranges can have no corresponding cell in sheetData.
                if (index.Merges!=null) keys.UnionWith(index.Merges.Keys);
                foreach (int key in keys.OrderBy(k=>k))
                    AddTile(target,name,index,(key%2048)*Columns,(key/2048)*Rows,art);
            }
            else
                for (int r=0;r<=lastRow;r+=Rows)
                    for (int c=0;c<=lastCol;c+=Columns)
                        AddTile(target,name,index,c,r,art);
        }

        static void AddTile(List<Tile> target,string name,IndexedSheet index,int col,int row,Dictionary<int,List<SheetDrawing>> art)
        {
            if (target.Count>=100000) throw new NotSupportedException("表示範囲が多すぎます。");
            List<SheetDrawing> drawings;
            art.TryGetValue(TileKey(col,row),out drawings);
            target.Add(new Tile { Sheet=name,Row=row,Col=col,Index=index,Drawings=drawings });
        }

        void DrawTile(PageFrame frame,Tile tile)
        {
            int col=tile.Col,row=tile.Row;
            FinishArt(tile);
            frame.Tile=tile;
            frame.FirstColumn=col;
            frame.FirstRow=row;
            frame.Label=tile.Sheet+"   "+Column(col+1)+(row+1)+" – "+Column(Math.Min(16384,col+Columns))+(row+Rows);
            frame.Cells=ReadCells(tile);
            using (var canvas=new QuickCanvas(frame,Gutter+CellWidth*Columns,Top+CellHeight*Rows))
            {
                Grid(canvas,col,row,tile.Index);
                var merges=tile.Index.Merged(tile);
                if (merges!=null)
                    foreach (var entry in merges)
                    {
                        var rect=CellRect(entry.Key%Columns,entry.Key/Columns);
                        rect.Width*=Math.Min(Columns-entry.Key%Columns,entry.Value.Width);
                        rect.Height*=Math.Min(Rows-entry.Key/Columns,entry.Value.Height);
                        var c=frame.Cells[entry.Key];
                        canvas.Box(rect,c==null ? Color.White : c.Look.Fill,true,true);
                    }
                DrawCells(canvas,frame.Cells,merges);
                if (tile.Drawings==null) return;
                foreach (var item in tile.Drawings)
                {
                    stop.ThrowIfCancellationRequested();
                    if (item.Shape!=null && item.Path==null)
                    {
                        canvas.Flow(item.Shape,Gutter-col*CellWidth,Top-row*CellHeight);
                        continue;
                    }
                    RectangleF rect=item.Bounds;
                    rect.Offset(Gutter-col*CellWidth,Top-row*CellHeight);
                    if (item.Bytes!=null) DrawBitmap(canvas,item.Bytes,rect);
                    else if (item.Path!=null) ImageAt(canvas,item.Path,rect);
                }
            }
        }

        internal static string CellAt(PageFrame frame,RectangleF region)
        {
            int col=frame.FirstColumn+Math.Max(0,(int)((region.Left*(Gutter+Columns*CellWidth)-Gutter+.01f)/CellWidth));
            int row=frame.FirstRow+Math.Max(0,(int)((region.Top*(Top+Rows*CellHeight)-Top+.01f)/CellHeight));
            if (frame.Tile!=null)
            {
                var index=frame.Tile.Index;
                if (index.RowMap!=null) row=index.RowMap.Source(row);
                if (index.ColMap!=null) col=index.ColMap.Source(col);
            }
            if (row<0) return "行";
            if (col<0) return "列";
            return Column(Math.Min(16384,col+1))+(row+1);
        }

        static void Grid(QuickCanvas canvas,int col,int row,IndexedSheet sheet)
        {
            // UI grid lines are not artwork from the workbook.
            canvas.Box(new RectangleF(0,0,canvas.Width,Top),Color.AliceBlue,false,true);
            canvas.Box(new RectangleF(0,Top,Gutter,canvas.Height-Top),Color.AliceBlue,false,true);
            for (int c = 0; c < Columns && col+c<16384; c++)
            {
                float x = Gutter+c*CellWidth;
                canvas.Box(new RectangleF(x,Top,1,canvas.Height),Color.Gainsboro,false,true);
                int physical=sheet.ColMap==null ? col+c : sheet.ColMap.Source(col+c);
                canvas.Run(physical<0 ? "—" : Column(physical+1),x+25,10,x+CellWidth,10,true,Color.SlateGray,false);
            }
            for (int r = 0; r < Rows; r++)
            {
                float y = Top+r*CellHeight;
                canvas.Box(new RectangleF(Gutter,y,canvas.Width,1),Color.Gainsboro,false,true);
                int physical=sheet.RowMap==null ? row+r : sheet.RowMap.Source(row+r);
                canvas.Run(physical<0 ? "—" : (physical+1).ToString(),2,y+1,Gutter,9,false,Color.SlateGray,false);
            }
        }

        XmlReader sharedReader;
        readonly List<string> shared=new List<string>();
        readonly List<int> stringOffsets=new List<int>();
        Stream stringStore;
        BinaryWriter stringWriter;
        BinaryReader stringReader;
        long stringEnd;

        string SharedAt(int id)
        {
            if (sharedReader==null)
            {
                var part=SheetEntry("xl/sharedStrings.xml");
                sharedReader=StreamXml(part.Open());
                if (part.Length>8L<<20)
                {
                    stringStore=Scratch(part.Length);
                    stringWriter=new BinaryWriter(stringStore);
                    stringReader=new BinaryReader(stringStore);
                }
            }
            int count=stringStore==null ? shared.Count : stringOffsets.Count;
            if (id<0) throw new InvalidDataException("共有文字列の番号が不正です。");
            if (id<count)
            {
                if (stringStore==null) return shared[id];
                if (stringStore.Position!=stringOffsets[id]) stringStore.Position=stringOffsets[id];
                return stringReader.ReadString();
            }
            if (stringStore!=null && stringStore.Position!=stringEnd) stringStore.Position=stringEnd;
            while (sharedReader.Read())
            {
                if (sharedReader.NodeType!=XmlNodeType.Element || sharedReader.LocalName!="si") continue;
                string value=RichString(sharedReader);
                if (stringStore==null) shared.Add(value);
                else
                {
                    stringOffsets.Add(checked((int)stringStore.Position));
                    stringWriter.Write(value);
                    stringEnd=stringStore.Position;
                }
                stop.ThrowIfCancellationRequested();
                if (count++==id) return value;
            }
            throw new InvalidDataException("共有文字列が見つかりません。");
        }

        CellLook[] looks;
        bool hasStrings;
        void ReadStyles()
        {
            hasStrings=zip.GetEntry("xl/sharedStrings.xml")!=null;
            var format=zip.GetEntry("xl/styles.xml")==null ? null : Part("xl/styles.xml");
            var fonts=Children(format,"fonts");
            var fills=Children(format,"fills");
            var borders=Children(format,"borders");
            var styles=Children(format,"cellXfs");
            looks=new CellLook[styles.Length];
            for (int i=0;i<styles.Length;i++)
            {
                var font=fonts.ElementAtOrDefault((int)Number(styles[i],"fontId"));
                var fill=fills.ElementAtOrDefault((int)Number(styles[i],"fillId"));
                var border=borders.ElementAtOrDefault((int)Number(styles[i],"borderId"));
                var look=looks[i]=new CellLook { Ink=Ink(Attr(Find(font,"color"),"rgb"),Color.Black),
                    Fill=Ink(Attr(Find(fill,"fgColor"),"rgb"),Color.White),Bold=Bold(font),
                    Size=Math.Min(11,Number(Find(font,"sz"),"val",10)) };
                int edge=0;
                foreach (var side in new[]{"left","top","right","bottom"})
                {
                    var line=Find(border,side);
                    string style=Attr(line,"style");
                    if (!String.IsNullOrEmpty(style) && style!="none")
                    {
                        var color=Ink(Attr(Find(line,"color"),"rgb"),Color.Black);
                        look.Edges[edge]=color;
                        look.Widths[edge]=style=="thick" || style=="double" ? 3 : style.StartsWith("medium") ? 2 : 1;
                        look.BorderKey+=edge+style+color.ToArgb()+"|";
                    }
                    edge++;
                }
            }
        }

        static readonly GridCell[] NoCells=new GridCell[Rows*Columns];
        IndexedSheet loadedIndex;
        int loadedRow,loadedCol;
        Dictionary<int,GridCell[]> stripe;
        GridCell[] ReadRaw(IndexedSheet index,int col,int row)
        {
            // Reuse a whole stripe across adjacent horizontal tiles for ordinary
            // sheets, but never retain a 16,384-column stripe of objects.
            int selected=index.Store!=null && index.LastCol<256 ? -1 : col;
            GridCell[] cells;
            if (index==loadedIndex && row==loadedRow && selected==loadedCol)
                return stripe.TryGetValue(col,out cells) ? cells : NoCells;
            var block=new Dictionary<int,GridCell[]>();
            int current=row-1,previous=-1;
            using (var r=index.Range(col,row))
                while (r.Read())
                {
                    if (r.NodeType!=XmlNodeType.Element) continue;
                    if (r.LocalName=="row")
                    {
                        stop.ThrowIfCancellationRequested();
                        current=r["r"]==null ? current+1 : Int32.Parse(r["r"])-1;
                        previous=-1;
                        continue;
                    }
                    if (r.LocalName!="c") continue;
                    stop.ThrowIfCancellationRequested();
                    string address=r["r"];
                    var a=address==null ? new Point(previous+1,current) : Address(address);
                    previous=a.X;
                    int y=a.Y-row;
                    if (y<0 || y>=Rows || a.X<0 || a.X>=16384) throw new InvalidDataException("セル番地が不正です。");
                    int left=a.X/Columns*Columns;
                    if (selected>=0 && left!=selected) { SkipTree(r); continue; }
                    int x=a.X-left;
                    if (!block.TryGetValue(left,out cells)) block.Add(left,cells=new GridCell[Columns*Rows]);
                    int style;
                    Int32.TryParse(r["s"],out style);
                    var look=style>=0 && style<looks.Length ? looks[style] : CellLook.Default;
                    string type=r["t"], value="", formula=null, picture=null;
                    int vm;
                    if (cellPictures.Count!=0 && Int32.TryParse(r["vm"],out vm)) cellPictures.TryGetValue(vm,out picture);
                    int depth=r.Depth;
                    if (!r.IsEmptyElement)
                        while (r.Read() && r.Depth>depth)
                        {
                            if (r.NodeType!=XmlNodeType.Element) continue;
                            if (r.LocalName=="is") value=RichString(r);
                            else if (r.LocalName=="v") value=r.ReadString();
                            else if (r.LocalName=="f") formula=r.ReadString();
                        }
                    if (picture!=null) { value=""; formula=null; }
                    else if (type=="s" && value!="") value=SharedAt(Int32.Parse(value));
                    else if (type=="b") value=value=="1" ? "TRUE" : "FALSE";
                    else if (!String.IsNullOrEmpty(formula) && value=="") value="="+formula;
                    var rect=CellRect(x,y);
                    cells[x+y*Columns]=new GridCell { Value=value, Formula=String.IsNullOrEmpty(formula) ? null : "="+formula,
                        Look=look,Picture=picture,Color=look.Ink,Area=new RectangleF(
                        rect.X/(Gutter+Columns*CellWidth),rect.Y/(Top+Rows*CellHeight),
                        rect.Width/(Gutter+Columns*CellWidth),rect.Height/(Top+Rows*CellHeight)) };
                }
            loadedIndex=index;
            loadedRow=row;
            loadedCol=selected;
            stripe=block;
            return stripe.TryGetValue(col,out cells) ? cells : NoCells;
        }

        static RectangleF CellRect(int x,int y)
        {
            return new RectangleF(Gutter+x*CellWidth,Top+y*CellHeight,CellWidth,CellHeight);
        }

        void DrawCells(QuickCanvas canvas,GridCell[] cells,Dictionary<int,Size> merges)
        {
            for (int i=0;i<cells.Length;i++)
            {
                var cell=cells[i];
                if (cell==null) continue;
                var rect=CellRect(i%Columns,i/Columns);
                if (cell.Look.Fill.ToArgb()!=Color.White.ToArgb())
                    canvas.Box(rect,cell.Look.Fill,true,true);
                if (cell.Picture!=null) ImageAt(canvas,cell.Picture,rect);
            }
            for (int i=0;i<cells.Length;i++)
            {
                var cell=cells[i];
                if (cell==null) continue;
                int x=i%Columns,next=x+1;
                var look=cell.Look;
                if (look.BorderKey!="")
                    for (int edge=0;edge<4;edge++)
                        if (look.Widths[edge]>0)
                            canvas.Border(CellRect(x,i/Columns),edge,look.Edges[edge],look.Widths[edge]);
                Size span;
                if (merges!=null && merges.TryGetValue(i,out span)) next=Math.Min(Columns,x+span.Width);
                else while (next<Columns && cells[i+next-x]==null) next++;
                canvas.Run(cell.Value,Gutter+x*CellWidth+2,Top+(i/Columns)*CellHeight+1,
                    Gutter+next*CellWidth-1,look.Size,look.Bold,cell.Color,false);
            }
        }
    }
}
