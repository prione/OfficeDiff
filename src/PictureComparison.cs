using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // Entries and legacy arrays belong to one open document. A name or CRC
        // is never enough to establish equality. No decoded image is retained.
        internal struct PictureSource
        {
            internal ZipArchiveEntry Part;
            internal byte[] Bytes;
            internal object Key { get { return (object)Part ?? Bytes; } }
            internal int Length { get { return Part==null ? Bytes.Length : (int)Part.Length; } }
            internal Stream Open() { return Part==null ? new MemoryStream(Bytes,false) : Part.Open(); }
        }

        PictureSource Source(string path,byte[] bytes,bool charge)
        {
            stop.ThrowIfCancellationRequested();
            if (bytes!=null)
            {
                if (bytes.Length>32L<<20) throw new InvalidDataException("画像が大きすぎます。");
                return new PictureSource { Bytes=bytes };
            }
            var part=charge ? Entry(path) : zip.GetEntry(path);
            if (part==null || part.Length>32L<<20) throw new InvalidDataException("画像を読み込めません。");
            return new PictureSource { Part=part };
        }

        byte[] pictureBuffer;
        struct Match
        {
            internal object Partner;
            internal bool Validated;
        }
        Dictionary<object,Match> equalPictures;
        int ReadPicture(Stream input)
        {
            if (pictureBuffer==null) pictureBuffer=new byte[65536];
            int pos=0;
            while (pos<pictureBuffer.Length)
            {
                int n=input.Read(pictureBuffer,pos,pictureBuffer.Length-pos);
                if (n==0) break;
                pos+=n;
            }
            return pos;
        }

        static Image DecodePicture(Stream stream)
        {
            stream.Position=0;
            var image=Image.FromStream(stream,false,false);
            try
            {
                if ((long)image.Width*image.Height>32000000)
                    throw new InvalidDataException("画像の画素数が多すぎます。");
                return image;
            }
            catch { image.Dispose();throw; }
        }

        // The stream must outlive its GDI+ image. Only keep the most recent
        // small picture while painting this single canvas, never across pages.
        internal sealed class PicturePainter : IDisposable
        {
            object key;
            MemoryStream data;
            Image image;

            internal void Paint(Package book,PictureSource source,Action<Image> paint)
            {
                book.stop.ThrowIfCancellationRequested();
                if (!Object.ReferenceEquals(key,source.Key))
                {
                    Dispose();
                    data=source.Part==null ? new MemoryStream(source.Bytes,false) : new MemoryStream(source.Length);
                    if (source.Part!=null)
                        using (var input=source.Open())
                        {
                            int count;
                            while ((count=book.ReadPicture(input))!=0)
                            {
                                book.stop.ThrowIfCancellationRequested();
                                if (data.Length+count>source.Length) throw new InvalidDataException("画像のサイズが不正です。");
                                data.Write(book.pictureBuffer,0,count);
                            }
                            if (data.Length!=source.Length) throw new EndOfStreamException();
                        }
                    image=DecodePicture(data);
                    key=source.Key;
                }
                paint(image);
                if (data.Length+4L*image.Width*image.Height>8L<<20) Dispose();
            }

            public void Dispose()
            {
                if (image!=null) image.Dispose();
                if (data!=null) data.Dispose();
                image=null;data=null;key=null;
            }
        }

        internal bool SamePicture(PictureSource left,Package other,PictureSource right,bool validate)
        {
            stop.ThrowIfCancellationRequested();
            if (left.Length!=right.Length) return false;
            Match known;
            if (equalPictures!=null && equalPictures.TryGetValue(left.Key,out known) &&
                Object.ReferenceEquals(known.Partner,right.Key) && (!validate || known.Validated)) return true;
            // A scan of a document page used to decode both sides. Validate one
            // identical image on first use so corrupt data still fails the scan.
            // The worksheet fast path stays streaming, even for large pictures.
            using (var check=validate && left.Part!=null ? new MemoryStream(left.Length) : null)
            using (var x=left.Open())
            using (var y=right.Open())
            {
                int total=0;
                for (;;)
                {
                    stop.ThrowIfCancellationRequested();
                    int n=ReadPicture(x);
                    if (n!=other.ReadPicture(y)) return false;
                    if (n==0) break;
                    if (!ByteBlocks.Same(pictureBuffer,other.pictureBuffer,n)) return false;
                    total+=n;
                    if (total>left.Length) throw new InvalidDataException("画像のサイズが不正です。");
                    if (check!=null) check.Write(pictureBuffer,0,n);
                }
                if (total!=left.Length) throw new EndOfStreamException();
                if (validate)
                    using (var data=check ?? new MemoryStream(left.Bytes,false))
                    using (var image=DecodePicture(data)) { }
            }
            if (equalPictures==null) equalPictures=new Dictionary<object,Match>();
            if (equalPictures.Count>=128) equalPictures.Clear();
            equalPictures[left.Key]=new Match {Partner=right.Key,Validated=validate};
            return true;
        }
    }

    // Only background pages defer pictures. Keep the comparison coordinates
    // after mixed-format alignment, in painting order, until both sides exist.
    sealed class ScanPictures
    {
        struct Placement
        {
            internal Package.PictureSource Source;
            internal RectangleF Area;
        }
        readonly Package owner;
        readonly List<Placement> items=new List<Placement>();
        internal ScanPictures(Package owner) { this.owner=owner; }
        internal bool Any { get { return items.Count!=0; } }

        internal void Add(Package.PictureSource source,RectangleF area)
        {
            items.Add(new Placement {Source=source,Area=area});
        }

        internal bool SameAs(ScanPictures other)
        {
            if (items.Count!=other.items.Count) return false;
            for (int i=0;i<items.Count;i++)
                if (items[i].Area!=other.items[i].Area) return false;
            for (int i=0;i<items.Count;i++)
                if (!owner.SamePicture(items[i].Source,other.owner,other.items[i].Source,true)) return false;
            return true;
        }

        internal void Paint(Graphics layer)
        {
            using (var painter=new Package.PicturePainter())
                foreach (var item in items)
                    painter.Paint(owner,item.Source,image=>layer.DrawImage(image,item.Area));
        }
    }
}
