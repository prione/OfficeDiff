using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Xml.Linq;
using b2xtranslator.Spreadsheet.XlsFileFormat;
using b2xtranslator.Spreadsheet.XlsFileFormat.DataContainer;

namespace OfficeDiff
{
    // The binary reader maps cells/styles but omits pictures from drawing parts.
    // BIFF8 stores the image table globally and Escher anchors on each worksheet.
    internal sealed partial class Package
    {
        // For value sheets retain the parsed row index. Only materialize XML
        // cells for the visible tile. Formula sheets need the full mapper.
        static void IndexValues(XlsDocument book,Dictionary<string,IndexedSheet> index)
        {
            int styleBase=book.WorkBookData.styleData.XFCellStyleDataList.Count;
            foreach (var source in book.WorkBookData.boundSheetDataList)
            {
                var sheet=source as WorkSheetData;
                if (sheet==null || sheet.rowDataTable==null || sheet.rowDataTable.Count==0) continue;
                var rows=sheet.rowDataTable;
                var view=new IndexedSheet();
                bool canIndex=true;
                foreach (var row in rows.Values)
                {
                    view.LastRow=Math.Max(view.LastRow,row.Row);
                    foreach (var cell in row.Cells)
                    {
                        if (cell is FormulaCell) { canIndex=false; break; }
                        view.LastCol=Math.Max(view.LastCol,cell.Col);
                    }
                    if (!canIndex) break;
                }
                if (!canIndex) continue;
                view.Range=(col,first) => {
                    var range=new XElement("sheetData");
                    for (int i=first; i<first+Rows; i++)
                    {
                        RowData row;
                        if (!rows.TryGetValue(i,out row)) continue;
                        foreach (var cell in row.Cells)
                        {
                            if (cell.Col<col || cell.Col>=col+Columns) continue;
                            var elem=new XElement("c",new XAttribute("r",Column(cell.Col+1)+(cell.Row+1)),
                                new XElement("v",cell.getValue()));
                            if (cell.TemplateID>15) elem.SetAttributeValue("s",cell.TemplateID-styleBase);
                            if (cell is StringCell) elem.SetAttributeValue("t","s");
                            range.Add(elem);
                        }
                    }
                    return range.CreateReader();
                };
                index.Add(sheet.boundsheetRecord.stName.Value,view);
                sheet.rowDataTable=new SortedList<int,RowData>();
            }
        }

        sealed class PlacedImage
        {
            public RectangleF Bounds;
            public byte[] Bytes;
        }
        readonly Dictionary<string,List<PlacedImage>> placed = new Dictionary<string,List<PlacedImage>>();

        void WorkbookPictures(Stream workbook)
        {
            var names = new Dictionary<long,string>();
            var images = new List<byte[]>();
            var header = new BinaryReader(workbook);
            var fonts=new LegacyFonts();
            var boxes=new Dictionary<int,LegacyText>();
            LegacyText text=null;
            bool continuation = false;
            string sheet = null;
            MemoryStream art = null;
            while (workbook.Position+4 <= workbook.Length)
            {
                long pos = workbook.Position;
                int tag = header.ReadUInt16(), length = header.ReadUInt16();
                long end = workbook.Position+length;
                if (end > workbook.Length || (tag == 0 && length == 0)) break;
                if (text!=null && tag!=0x3c) text=null;
                if (names.ContainsKey(pos))
                {
                    sheet = names[pos];
                    art = null;
                }
                if (tag == 0x85 && sheet == null && length >= 8)
                {
                    long offset = header.ReadUInt32();
                    header.ReadUInt16();
                    int count = header.ReadByte();
                    bool wide = (header.ReadByte() & 1) != 0;
                    int size = wide ? 2*count : count;
                    if (size <= length-8)
                        names[offset] = (wide ? Encoding.Unicode : Encoding.GetEncoding(28591)).GetString(header.ReadBytes(size));
                }
                else if (sheet==null && (tag==0x31 || tag==0x92))
                    fonts.Read(tag,header.ReadBytes(length));
                else if (tag==0x1b6 && art!=null && length>=14)
                    boxes[(int)art.Length]=text=new LegacyText(header.ReadBytes(length));
                else if (tag==0x3c && text!=null && !text.Complete)
                    text.Continue(header.ReadBytes(length));
                else if (tag == 0xeb || tag == 0xec)
                {
                    if (art == null) art = new MemoryStream();
                    art.Write(header.ReadBytes(length),0,length);
                }
                else if (tag==0x3c && art!=null)
                {
                    // A new Escher fragment can start in CONTINUE after OBJ or
                    // after the last TxO run, even without another MSODRAWING.
                    byte[] block=header.ReadBytes(length);
                    if (!continuation && length>=8 && block[3]==0xf0 && block[2]<=0x22)
                        continuation=true;
                    if (continuation) art.Write(block,0,length);
                }
                else if (tag == 0x0a && art != null)
                {
                    var layer=new LegacyLayer(images,fonts,boxes);
                    layer.Parse(art.GetBuffer(),(int)art.Length);
                    if (sheet!=null && layer.Items.Count>0)
                    {
                        binaryLayers[sheet]=layer;
                        if (layer.Pictures.Count>0) placed[sheet]=layer.Pictures;
                    }
                    boxes=new Dictionary<int,LegacyText>();
                    art.Dispose();
                    art = null;
                }
                continuation = tag == 0xeb || tag == 0xec || (tag == 0x3c && continuation);
                workbook.Position = end;
            }
        }

        readonly Dictionary<string,LegacyLayer> binaryLayers=new Dictionary<string,LegacyLayer>();

        static PointF SheetPoint(byte[] data,int p)
        {
            return new PointF(CellWidth*(BitConverter.ToUInt16(data,p)+BitConverter.ToUInt16(data,p+2)/1024f),
                CellHeight*(BitConverter.ToUInt16(data,p+4)+BitConverter.ToUInt16(data,p+6)/256f));
        }

        static byte[] EmbeddedBitmap(byte[] b,int p,int end)
        {
            if (end-p < 44) return null;
            p += 36+b[p+33];
            if (p > end-8) return null;
            int type = BitConverter.ToUInt16(b,p+2);
            if (type != 0xf01d && type != 0xf01e && type != 0xf02a) return null;
            int skip = 8+((b[p] & 16) != 0 ? 32 : 16)+1;
            int length = BitConverter.ToInt32(b,p+4);
            if (length <= skip-8 || length > end-p-8) return null;
            var picture = new byte[length+8-skip];
            Buffer.BlockCopy(b,p+skip,picture,0,picture.Length);
            return picture;
        }
    }
}
