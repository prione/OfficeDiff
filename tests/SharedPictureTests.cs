using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace OfficeDiff
{
    sealed partial class RenderSession
    {
        internal PagePair TestNeighbor(int n,bool ignore)
        {
            return Submit(()=>Cached(n,ignore)).GetAwaiter().GetResult();
        }
    }

    internal sealed partial class Package
    {
        internal static Package TestDrawing(Stream input)
        {
            return Archive("test.pptx",input);
        }

        internal void TestPlace(QuickCanvas canvas, RectangleF area)
        {
            canvas.PlacePicture(this,Source("ppt/media/a.png",null,true),area);
        }
    }

    static partial class Tests
    {
        static string RepeatedSlides(string name,bool changed=false,int shift=0,bool cover=false,
            bool inFront=false,bool corrupt=false,bool hide=false)
        {
            return Create(name+".pptx",zip=>{
                Add(zip,"ppt/presentation.xml","<presentation"+R+"><sldId id='1' r:id='x'/>"+
                    "<sldId id='2' r:id='y'/><sldId id='3' r:id='z'/></presentation>");
                Add(zip,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/a.xml","x")+
                    Rel("slides/a.xml","y")+Rel("slides/c.xml","z")+"</Relationships>");
                if (corrupt) Add(zip,"ppt/media/a.png","invalid");
                else ImagePart(zip,"ppt/media/a.png",false);
                ImagePart(zip,"ppt/media/b.png",changed);
                foreach (var part in new[]{"a","c"})
                {
                    string media=part=="a"?"a":"b";
                    Add(zip,"ppt/slides/_rels/"+part+".xml.rels","<Relationships>"+Rel("../media/"+media+".png")+"</Relationships>");
                    string bounds="<xfrm><off x='"+(300000+shift)+"' y='300000'/><ext cx='2540000' cy='1524000'/></xfrm>";
                    string image="<pic><blip r:embed='i'/><spPr>"+bounds+"</spPr></pic>";
                    string box=cover?"<sp><spPr>"+bounds+"<solidFill><srgbClr val='118813'/></solidFill></spPr></sp>":"";
                    Add(zip,"ppt/slides/"+part+".xml","<slide"+R+">"+(inFront?box:"")+
                        (hide && part=="c" ? "" : image)+(inFront?"":box)+"</slide>");
                }
            });
        }

        static void TestSharedPictures()
        {
            string a=RepeatedSlides("common");
            string b=RepeatedSlides("changed",true);
            var stream=new TrackReads(a);
            using (var doc=Package.TestDrawing(stream))
            using (var frame=new PageFrame())
            using (var canvas=new QuickCanvas(frame,500,500))
            {
                long start=stream.BytesRead;
                doc.TestPlace(canvas,new RectangleF(20,20,120,80));
                long once=stream.BytesRead;
                doc.TestPlace(canvas,new RectangleF(20,120,120,80));
                Check(once>start && stream.BytesRead==once && frame.Pictures.Count==2,
                    "one read for two placements on a visible canvas");
            }
            using (var left=Package.TestDrawing(new TrackReads(a)))
            using (var right=Package.TestDrawing(new TrackReads(a)))
            {
                var l=new TrackReads(a);
                var r=new TrackReads(a);
                using (var x=Package.TestDrawing(l))
                using (var y=Package.TestDrawing(r))
                {
                    for (int i=0;i<2;i++)
                    {
                        long start=l.BytesRead+r.BytesRead;
                        using (var pair=new PagePair {Left=new PageFrame {PendingPictures=new ScanPictures(x)},
                                                       Right=new PageFrame {PendingPictures=new ScanPictures(y)}})
                        {
                            var pos=new RectangleF(5+i*20,5,80,80);
                            using (var c=new QuickCanvas(pair.Left,500,500)) x.TestPlace(c,pos);
                            using (var c=new QuickCanvas(pair.Right,500,500)) y.TestPlace(c,pos);
                            pair.Compare(true);
                            Check(!pair.Changed && (l.BytesRead+r.BytesRead>start)==(i==0),
                                "verified picture pair reused at another location "+i);
                        }
                    }
                }
                // Legacy Visio and Excel own their image arrays rather than ZIP entries.
                var legacy=new Package.PictureSource {Bytes=new byte[]{1,2,3,4}};
                var second=new Package.PictureSource {Bytes=new byte[]{1,2,3,4}};
                Check(left.SamePicture(legacy,right,second,false) && left.SamePicture(legacy,right,second,false),
                    "legacy picture data is reusable");
                second.Bytes=new byte[]{1,2,3,5};
                Check(!left.SamePicture(legacy,right,second,false),"different legacy source still compared");
            }
            using (var s=new RenderSession())
            {
                s.Start(new[]{a,b},None).Wait();
                Check(s.ScanForList(2,true,None,1).Result.Count==0,"scan neighbor unchanged");
                var cached=s.TestNeighbor(2,true);
                Check(cached!=null && cached.Left.PendingPictures==null && cached.Left.Pictures.Count==1,
                    "neighbor contains an actual display surface");
                Check(s.Prefetch(1,true,None).Result && Object.ReferenceEquals(cached,s.TestNeighbor(2,true)),
                    "prefetch keeps already rendered neighbor");
                Check(s.ScanEntries(2,true,None).Result.Count==0 && Object.ReferenceEquals(cached,s.TestNeighbor(2,true)),
                    "scan borrows prefetched pair");
                using (var visible=s.Display(2,true,None).Result)
                    Check(Object.ReferenceEquals(cached,visible) && s.TestNeighbor(2,true)==null,
                        "display takes ownership of rendered neighbor");
                var hit=s.ScanForList(3,true,None,1).Result;
                Check(hit.Count!=0 && hit.All(e=>e.Type==3) && s.TestNeighbor(3,true)==null,
                    "nonadjacent scan detects replacement and retains no page");
                CheckScanEntries(s,3,true);
                Check(s.Prefetch(2,true,None).Result && s.TestNeighbor(3,false)==null,"whitespace mode separates neighbors");
                s.Swapped=true;
                Check(s.TestNeighbor(3,true)==null,"swapping separates neighbors");
                CheckScanEntries(s,3,true);
                try
                {
                    s.ScanEntries(2,true,new CancellationToken(true)).GetAwaiter().GetResult();
                    throw new Exception("scan accepted cancellation");
                }
                catch (OperationCanceledException) { Check(true,"cancelled scans never borrow a pair"); }
            }
            string covered=RepeatedSlides("covered",cover:true);
            foreach (var test in new[]{
                new[]{a,RepeatedSlides("moved",shift:500000),"changed"},
                new[]{a,RepeatedSlides("deleted",hide:true),"changed"},
                new[]{covered,RepeatedSlides("coveredChanged",changed:true,cover:true),"same"},
                new[]{covered,RepeatedSlides("front",cover:true,inFront:true),"changed"}})
                using (var s=new RenderSession())
                {
                    s.Start(new[]{test[0],test[1]},None).Wait();
                    Check((s.ScanEntries(3,true,None).Result.Count>0)==(test[2]=="changed"),
                        "preserve layer order and image geometry "+Path.GetFileName(test[1]));
                    CheckScanEntries(s,3,true);
                }
            string bad=RepeatedSlides("broken",corrupt:true);
            using (var s=new RenderSession())
            {
                s.Start(new[]{bad,bad},None).Wait();
                bool rejected=false;
                try { s.ScanEntries(2,true,None).GetAwaiter().GetResult(); }
                catch (ArgumentException) { rejected=true; }
                catch (OutOfMemoryException) { rejected=true; } // GDI+ rejects invalid image formats with this status.
                Check(rejected,"equal malformed data cannot enter the validated picture cache");
            }
            using (var s=new RenderSession())
            {
                s.Start(new[]{Worksheet("searchLeft","","A97",picture:0),
                    Worksheet("searchRight","","A97",picture:1)},None).Wait();
                Check(FindSheet(s)==2,"foreground finds picture change");
                var ready=s.TestNeighbor(2,true);
                using (var visible=s.Display(2,true,None).Result)
                    Check(ready!=null && Object.ReferenceEquals(ready,visible) && visible.Changed,
                        "foreground picture search passes its full render to the viewer");
            }
        }
    }
}
