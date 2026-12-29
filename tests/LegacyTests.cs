using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace OfficeDiff
{
    static partial class Tests
    {
        static void AssertDirect(string a,string b,string expected)
        {
            var token=CancellationToken.None;
            using (var session=new RenderSession())
            {
                session.Start(new[]{a,b},token).GetAwaiter().GetResult();
                using (var pair=session.Read(1,true,token).GetAwaiter().GetResult())
                {
                    string marks=(pair.Before.Text.Count+pair.After.Text.Count>0 ? "T" : "")+
                        (pair.After.Colors.Count>0 ? "C" : "")+(pair.After.Graphics.Count>0 ? "G" : "");
                    if (expected=="S")
                    {
                        Check(!pair.Changed,"legacy whitespace ignored");
                        pair.Compare(false);
                        Check(pair.Changed,"legacy whitespace opt-in");
                    }
                    else Check(marks==expected && (marks!="" || !pair.Changed),
                        Path.GetFileName(a)+" vs "+Path.GetFileName(b)+" "+marks+" expected "+expected);
                }
                if (session.Pages>1)
                    using (var other=session.Read(session.Pages,true,token).GetAwaiter().GetResult())
                        Check(!other.Changed,"unchanged final page");
            }
        }

        static void TestBinaryOffice()
        {
            // Synthetic Office 97-2003 pairs, also exercised under extensionless SVN names.
            using (var data=typeof(Tests).Assembly.GetManifestResourceStream("legacy.zip"))
            using (var zip=new ZipArchive(data,ZipArchiveMode.Read))
                foreach (var item in new[]{"colors.xls","images.xls","text.doc","space.doc","slides.ppt"})
                {
                    string a=Path.Combine(dir,"old-"+item);
                    string b=Path.Combine(dir,"r123-"+item.Replace('.','-'));
                    using (var input=zip.GetEntry("0-"+item).Open())
                    using (var file=File.Create(a)) input.CopyTo(file);
                    using (var input=zip.GetEntry("1-"+item).Open())
                    using (var file=File.Create(b)) input.CopyTo(file);
                    string expected=item=="space.doc" ? "S" : item=="colors.xls" ? "TC" : item=="text.doc" ? "TCG" : "TG";
                    AssertDirect(a,b,expected);
                    AssertDirect(a,a,"");
                    if (item=="images.xls" || item=="text.doc" || item=="slides.ppt")
                    {
                        var source=zip.GetEntry("0-"+item+"x");
                        string original=Path.Combine(dir,"source-"+item.Replace('.','-'));
                        using (var input=source.Open())
                        using (var file=File.Create(original)) input.CopyTo(file);
                        AssertDirect(a,original,"");
                        AssertDirect(original,a,"");
                        AssertDirect(original,b,expected);
                        if (item=="text.doc") TestAlignmentSwitch(a,original);
                    }
                    if (item=="images.xls")
                    {
                        var old=Package.Read(a);
                        var picture=old.Parts[0].Images[0];
                        Check(Package.ImageBytes(a,picture).Length>0,"legacy Excel list picture");
                    }
                    if (item=="colors.xls")
                    {
                        string modern=Create("mixed.xlsx",z=>{
                            Add(z,"xl/workbook.xml","<workbook"+R+"><sheets><sheet name='Sheet1' r:id='i'/></sheets></workbook>");
                            Add(z,"xl/_rels/workbook.xml.rels","<Relationships>"+Rel("worksheets/s.xml")+"</Relationships>");
                            Add(z,"xl/worksheets/s.xml","<worksheet><sheetData><row r='3'><c r='A3'><v>75</v></c></row></sheetData></worksheet>");
                        });
                        AssertDirect(a,modern,"T");
                    }
                }
        }

        static void TestDiagram()
        {
            var files=new string[2];
            for (int i=0;i<2;i++)
                files[i]=Create(i+".vsdx",z=>{
                    Add(z,"visio/pages/pages.xml","<Pages"+R+"><Page Name='図面'><PageSheet/><Rel r:id='i'/></Page></Pages>");
                    Add(z,"visio/pages/_rels/pages.xml.rels","<Relationships>"+Rel("page1.xml")+"</Relationships>");
                    Add(z,"visio/pages/page1.xml","<PageContents><Shapes><Shape Type='Shape'>"+
                        "<Cell N='PinX' V='2'/><Cell N='PinY' V='2'/><Cell N='Width' V='2'/><Cell N='Height' V='1'/>"+
                        "<Cell N='FillForegnd' V='"+(i==0?"#eeeeee":"#ffff00")+"'/>"+
                        "<Section N='Character'><Row><Cell N='Color' V='"+(i==0?"#118811":"#ff0000")+"'/></Row></Section>"+
                        "<Text>図"+i+"</Text></Shape></Shapes></PageContents>");
                });
            AssertDirect(files[0],files[1],"TCG");
            AssertDirect(files[0],files[0],"");
        }
    }
}
