using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package : IDisposable
    {
        CancellationToken stop;
        internal const int MaxPagePictures=48;
        internal const long PageBudget=256L<<20;
        int pictureBudget;
        readonly SurfacePool surfaces=new SurfacePool();
        readonly List<Action<PageFrame>> views = new List<Action<PageFrame>>();
        public int PageCount { get { return views.Count; } }

        public static Package Direct(string path,CancellationToken token,bool preview = false,bool pairWord=false)
        {
            var book = path=="\0left.xlsx" || path=="\0right.xlsx"
                ? Archive(path.Substring(1),Program.Resource(path.Substring(1))) : Open(path,true);
            try
            {
                token.ThrowIfCancellationRequested();
                book.stop = token;
                if (book.Kind == "Word")
                {
                    book.PrepareWord();
                    if (pairWord) return book;
                    book.wordBlocks=book.wordBlocks.SelectMany(e=>e.Name.LocalName=="tbl" ?
                        LayoutRows(e,true) : new[]{e}).ToList();
                    foreach (var step in book.WordSteps(null,book.wordBlocks.Count)) { }
                    book.wordBlocks=null;book.wordRoot=null;
                }
                else if (book.Kind == "PowerPoint") book.SlidePages();
                else if (book.Kind == "Excel") book.SheetPages(preview);
                else if (book.zip != null) book.VisioPages();
                if (book.views.Count == 0) throw new InvalidDataException("表示可能なページがありません。");
                return book;
            }
            catch { book.Dispose(); throw; }
        }

        public PageFrame Draw(int index, CancellationToken token, PageFrame reference = null,bool scanOnly=false)
        {
            token.ThrowIfCancellationRequested();
            if (index >= views.Count) return null;
            stop = token;
            pictureBudget = MaxPagePictures;
            remaining = PageBudget;
            var frame = new PageFrame { Reference = reference, Pool=surfaces };
            if (scanOnly) frame.PendingPictures=new ScanPictures(this);
            try { views[index](frame); return frame; }
            catch { frame.Dispose(); throw; }
            finally { frame.Reference = null; }
        }

        public void Dispose()
        {
            equalPictures=null;
            surfaces.Dispose();
            foreach (var rows in rowStores) rows.Dispose();
            if (stringStore != null) stringStore.Dispose();
            if (sharedReader != null) sharedReader.Dispose();
            if (zip != null) zip.Dispose();
        }

        XElement Part(string name)
        {
            stop.ThrowIfCancellationRequested();
            var entry = zip.GetEntry(name);
            if (entry == null || entry.Length > 32*1024*1024)
                throw new InvalidDataException("直接表示の上限を超えています。");
            using (var reader = Reader(name)) return XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }

        static XElement Find(XElement node,string tag)
        {
            return node == null ? null : node.Descendants().FirstOrDefault(x => x.Name.LocalName == tag);
        }

        static string Attr(XElement node,string key)
        {
            if (node == null) return null;
            var attr = node.Attributes().FirstOrDefault(x => x.Name.LocalName == key);
            return attr == null ? null : attr.Value;
        }

        static float Number(XElement node,string key,float fallback = 0)
        {
            float value;
            if (!Single.TryParse(Attr(node,key), NumberStyles.Float, CultureInfo.InvariantCulture,out value)
                || Single.IsInfinity(value) || Single.IsNaN(value)) return fallback;
            return value;
        }

        static Color Ink(string hex,Color fallback)
        {
            if (hex != null && hex.Length == 8) hex = hex.Substring(2);
            int rgb;
            return hex != null && hex.Length == 6 && Int32.TryParse(hex,NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,out rgb) ? Color.FromArgb(rgb | unchecked((int)0xff000000)) : fallback;
        }

        void QuickImage(QuickCanvas canvas,string part,XElement node,RectangleF rect,RectangleF? aligned=null)
        {
            string id = Attr(Find(node,"blip"),"embed") ?? Attr(Find(node,"imageData") ?? Find(node,"imagedata"),"id");
            if (id == null || rect.Width <= 0 || rect.Height <= 0) return;
            ImageAt(canvas,Resolve(part,id),rect,aligned);
        }

        void ImageAt(QuickCanvas canvas,string target, RectangleF rect,RectangleF? aligned=null)
        {
            stop.ThrowIfCancellationRequested();
            if (--pictureBudget < 0) throw new InvalidDataException("画像の多いページです。");
            canvas.PlacePicture(this,Source(target,null,true),rect,aligned);
        }

        void DrawBitmap(QuickCanvas canvas,byte[] bytes,RectangleF rect)
        {
            stop.ThrowIfCancellationRequested();
            if (--pictureBudget<0) throw new InvalidDataException("画像の多いページです。");
            canvas.PlacePicture(this,Source(null,bytes,true),rect);
        }
    }
}
