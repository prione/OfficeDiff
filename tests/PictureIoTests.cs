using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        internal static Package TestBook(Stream input)
        {
            var book=Archive("test.xlsx",input);
            book.SheetPages(false);
            return book;
        }
    }

    static partial class Tests
    {
        sealed class TrackReads : MemoryStream
        {
            public long BytesRead;
            public TrackReads(string path) : base(File.ReadAllBytes(path),false) {}
            public override int Read(byte[] buffer,int offset,int count)
            {
                int read=base.Read(buffer,offset,count);
                BytesRead+=read;
                return read;
            }
        }

        static void TestPictureIO()
        {
            string a=Worksheet("ioA","","A97",picture:0);
            string b=Worksheet("ioB","","A97",picture:0);
            string c=Worksheet("ioC","","A97",picture:1);
            var x=new TrackReads(a);
            var y=new TrackReads(b);
            using (var left=Package.TestBook(x))
            using (var right=Package.TestBook(y))
            using (var changed=Package.TestBook(new TrackReads(c)))
            {
                long startLeft=x.BytesRead,startRight=y.BytesRead;
                Check(left.CheckTile(left.Tiles[1],right,right.Tiles[1],true,true,None)==false,"equal picture pair");
                long once=x.BytesRead+y.BytesRead;
                Check(x.BytesRead>startLeft && y.BytesRead>startRight,"first check reads both image parts");
                Check(left.CheckTile(left.Tiles[1],right,right.Tiles[1],false,true,None)==false &&
                    x.BytesRead+y.BytesRead==once,"reusing identical picture parts should not reread their bytes");
                Check(left.CheckTile(left.Tiles[1],changed,changed.Tiles[1],true,true,None)==null,
                    "new comparison partner with same entry name needs pixel comparison");
                Check(left.CheckTile(left.Tiles[1],changed,changed.Tiles[1],true,true,None)==null,
                    "byte mismatch never becomes equality");
                try
                {
                    left.CheckTile(left.Tiles[1],right,right.Tiles[1],true,true,new CancellationToken(true));
                    throw new Exception("cancelled image match accepted");
                }
                catch (OperationCanceledException) { Check(true,"cached equality respects cancellation"); }
            }
            // More unique entries than the bound, then reuse an early entry.
            using (var file=File.Open(b,FileMode.Open,FileAccess.ReadWrite))
            using (var zip=new ZipArchive(file,ZipArchiveMode.Update))
                for (int i=0;i<129;i++) ImagePart(zip,"xl/media/p"+i+".png",false);
            var counted=new TrackReads(b);
            using (var left=Package.TestBook(counted))
            using (var right=Package.TestBook(new TrackReads(b)))
            {
                var l=left.Tiles[1];
                var r=right.Tiles[1];
                for (int i=0;i<129;i++)
                {
                    l.Drawings[0].Path=r.Drawings[0].Path="xl/media/p"+i+".png";
                    if (left.CheckTile(l,right,r,true,true,None)!=false) throw new Exception("mismatch "+i);
                }
                long last=counted.BytesRead;
                l.Drawings[0].Path=r.Drawings[0].Path="xl/media/p0.png";
                Check(left.CheckTile(l,right,r,true,true,None)==false && counted.BytesRead>last,
                    "evicted image is verified again after 129 distinct entries");
                r.Drawings[0].Bytes=new byte[]{1,2,3};
                Check(left.CheckTile(l,right,r,true,true,None)==null,"in-memory legacy data bypasses archive equality");
            }
            foreach (bool swapped in new[]{false,true})
                using (var s=new RenderSession())
                {
                    s.Start(new[]{a,c},None).GetAwaiter().GetResult();
                    s.Swapped=swapped;
                    var hit=s.FindSheetEntries(0,true,None,null).GetAwaiter().GetResult();
                    Check(hit.Page==2 && hit.Rows!=null && hit.Rows.Count>0,
                        "first image hit returns entries without a second draw, swapped="+swapped);
                    using (var pair=s.Read(2,true,None).GetAwaiter().GetResult())
                    {
                        var expected=s.Entries(2,pair);
                        Check(expected.Count==hit.Rows.Count && expected.Zip(hit.Rows,(l,r)=>l.SameTarget(r) &&
                            l.Category==r.Category && l.Area==r.Area && l.Detail==r.Detail &&
                            l.Location==r.Location).All(same=>same),"scan agrees with displayed image marks");
                    }
                    var again=s.FindSheetEntries(0,true,None,null).GetAwaiter().GetResult();
                    Check(again.Page==2 && again.Rows==null,"cached page flag has no stale descriptors");
                    CheckScanEntries(s,again.Page,true);
                    var end=s.FindSheetEntries(2,true,None,null).GetAwaiter().GetResult();
                    Check(end.Page==0 && end.Rows==null,"no stale rows after end");
                }
        }
    }
}
