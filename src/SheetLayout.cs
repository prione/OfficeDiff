using System;
using System.Drawing;

namespace OfficeDiff
{
    // Immutable once published to the UI. A sparse sheet needs one integer
    // per populated range, never an allocation for every intervening cell.
    internal sealed class SheetLayout
    {
        internal readonly int Start;
        readonly int[] keys;
        readonly Alignment.Map[] rows=new Alignment.Map[2],cols=new Alignment.Map[2];
        internal int Width,Height;
        internal Point End=Point.Empty;
        internal readonly bool[] Present=new bool[2];
        internal SheetLayout(int start,int count) { Start=start;keys=new int[count]; }
        internal void Add(int n,int side,Package.Tile tile)
        {
            if (!Present[side])
            {
                Present[side]=true;
                rows[side]=tile.Index.RowMap;cols[side]=tile.Index.ColMap;
                End.X=Math.Max(End.X,tile.Index.LastCol+(cols[side]==null ? 0 : cols[side].Extra));
                End.Y=Math.Max(End.Y,tile.Index.LastRow+(rows[side]==null ? 0 : rows[side].Extra));
            }
            keys[n-Start]=Key(tile.Col,tile.Row);
            End.X=Math.Max(End.X,tile.Col);
            End.Y=Math.Max(End.Y,tile.Row);
            Width=Math.Max(Width,Math.Min(16384+(cols[side]==null ? 0 : cols[side].Extra),tile.Col+Package.Columns));
            Height=Math.Max(Height,tile.Row+Package.Rows);
        }
        static int Key(int col,int row) { return (row/Package.Rows)*2048+col/Package.Columns; }
        internal int Number(int col,int row)
        {
            if (col<0 || row<0 || col>=Width || row>=Height) return 0;
            int i=Array.BinarySearch(keys,Key(col,row));
            return i<0 ? 0 : Start+i;
        }
        internal Point Origin(int n)
        {
            int key=keys[n-Start];
            return new Point((key%2048)*Package.Columns,(key/2048)*Package.Rows);
        }
        internal int Column(int side,int x) { return cols[side]==null ? x : cols[side].Source(x); }
        internal int Row(int side,int y) { return rows[side]==null ? y : rows[side].Source(y); }
        internal Point Position(int side,int col,int row)
        {
            return new Point(cols[side]==null ? col : cols[side].Position(col),
                             rows[side]==null ? row : rows[side].Position(row));
        }
        internal bool Address(string text,int side,out Point cell)
        {
            cell=Point.Empty;
            int col=0,row=0,i=0;
            text=text.Trim().ToUpperInvariant();
            if (i<text.Length && text[i]=='$') i++;
            while (i<text.Length && text[i]>='A' && text[i]<='Z')
            {
                col=col*26+(text[i++]-'A'+1);
                if (col>16384) return false;
            }
            if (i<text.Length && text[i]=='$') i++;
            while (i<text.Length && text[i]>='0' && text[i]<='9')
            {
                row=row*10+(text[i++]-'0');
                if (row>1048576) return false;
            }
            if (i!=text.Length || row==0 || col==0) return false;
            cell=Position(side,col-1,row-1);
            return cell.X>=0 && cell.Y>=0 && cell.X<Width && cell.Y<Height;
        }
    }

    sealed partial class RenderSession
    {
        internal SheetLayout[] Layouts {get;private set;}
        void IndexGrid()
        {
            var layouts=new SheetLayout[SheetStarts.Length];
            for (int i=0;i<layouts.Length;i++)
            {
                int start=SheetStarts[i],end=i+1<layouts.Length ? SheetStarts[i+1] : Pages+1;
                var sheet=layouts[i]=new SheetLayout(start,end-start);
                for (int n=start;n<end;n++)
                    for (int side=0;side<2;side++)
                    {
                        int ix=tileIndex[side][n-1];
                        if (ix!=Int32.MaxValue) sheet.Add(n,side,direct[side].Tiles[ix]);
                    }
            }
            Layouts=layouts;
        }
    }
}
