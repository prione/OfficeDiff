using System;
using System.Drawing;
using System.Threading;

namespace OfficeDiff
{
    static partial class Tests
    {
        static void DrawSample(PageFrame frame,int shift,int width,int height,Color ink,bool pixel,bool picture)
        {
            using (var canvas = new QuickCanvas(frame,1000,height))
            {
                canvas.Box(new RectangleF(100+shift,100,30,30),ink,true);
                canvas.Path(new[] { new PointF(170,100+shift),new PointF(190,120+shift) },
                    ink,Color.Transparent,false,new RectangleF(170,100+shift,20,20));
                if (!picture) return;
                using (var image = new Bitmap(32,32))
                {
                    using (var g = Graphics.FromImage(image)) g.Clear(Color.Navy);
                    if (pixel) image.SetPixel(16,16,Color.Red);
                    canvas.Picture(image,new RectangleF(10+shift,10,width,32));
                }
            }
        }

        static void Sample(string name,bool expected,int shift=0,int width=32,int height=500,
            bool align=true,bool pixel=false,bool picture=true,bool recolor=false)
        {
            using (var pair = new PagePair { Left=new PageFrame(),Right=new PageFrame() })
            {
                DrawSample(pair.Left,0,32,500,Color.Blue,false,true);
                if (align) pair.Right.Reference = pair.Left;
                DrawSample(pair.Right,shift,width,height,recolor ? Color.Green : Color.Blue,pixel,picture);
                pair.Compare(true);
                Check(pair.Changed == expected && (pair.After.Graphics.Count>0) == expected,name);
                if (align && shift==2 && !expected)
                    Check(pair.Left.Page.GetPixel(11,20)!=pair.Right.Page.GetPixel(11,20) &&
                        pair.Left.Page.Size != pair.Right.Page.Size,"original display geometry retained");
            }
        }

        static void TestAlignment()
        {
            Sample("two-pixel translation and short edge",false,shift:2,height:498);
            Sample("small resize",false,width:30);
            Sample("strict comparison",true,shift:1,align:false);
            Sample("larger move",true,shift:3);
            Sample("larger resize",true,width:35);
            Sample("larger aspect change",true,height:503);
            Sample("one changed pixel despite shift",true,shift:2,pixel:true);
            Sample("shape recolor despite shift",true,shift:1,recolor:true);
            Sample("deleted picture despite shift",true,shift:1,picture:false);

            // Both files are modern. A one-pixel edit must still show up.
            var slides = new string[2];
            for (int i=0;i<2;i++)
                slides[i] = Create("move"+i+".pptx",zip => {
                    Add(zip,"ppt/presentation.xml","<ppt"+R+"><sldSz cx='12700000' cy='6350000'/><sldId r:id='i'/></ppt>");
                    Add(zip,"ppt/_rels/presentation.xml.rels","<Relationships>"+Rel("slides/a.xml")+"</Relationships>");
                    Add(zip,"ppt/slides/a.xml","<slide><sp><spPr><xfrm><off x='"+(12700*(i+20))+"' y='127000'/>"+
                        "<ext cx='381000' cy='381000'/></xfrm><solidFill><srgbClr val='0000ff'/></solidFill></spPr></sp></slide>");
                });
            AssertDirect(slides[0],slides[1],"G");
        }

        // Word fixtures have a one-pixel discrepancy in the short page edge.
        static void TestAlignmentSwitch(string old,string modern)
        {
            var token = CancellationToken.None;
            using (var session = new RenderSession())
            {
                session.Start(new[] {old,modern},token).GetAwaiter().GetResult();
                Check(session.MixedFormats,"detect mixed formats by file content");
                using (var pair = session.Read(1,true,token,false).GetAwaiter().GetResult())
                    Check(pair.Changed,"disable mixed format correction");
                session.Swapped = true;
                using (var pair = session.Read(1,true,token).GetAwaiter().GetResult())
                    Check(!pair.Changed,"enable correction with swapped inputs");
            }
        }
    }
}
