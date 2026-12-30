using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;

namespace OfficeDiff
{
    static partial class Tests
    {
        const string R = " xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'";
        static string dir;
        static int passed;
        static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            Console.WriteLine("OK   " + name);
            passed++;
        }

        static void Add(ZipArchive zip, string name, string xml)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                writer.Write(xml);
        }

        static string Create(string name, Action<ZipArchive> write)
        {
            string file = Path.Combine(dir, name);
            using (var output = File.Create(file))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create)) write(zip);
            return file;
        }
        static string Rel(string target, string id = "i")
        {
            return "<Relationship Id='" + id + "' Target='" + target + "'/>";
        }
        static void ImagePart(ZipArchive zip, string path, bool changed)
        {
            using (var bitmap = new Bitmap(8, 6))
            using (var stream = zip.CreateEntry(path).Open())
            using (var buffer = new MemoryStream())
            {
                bitmap.SetPixel(3, 4, changed ? Color.Red : Color.Blue);
                bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
                buffer.Position = 0;
                buffer.CopyTo(stream);
            }
        }
        static Document Word(string name, bool revise, bool changeImage)
        {
            return Package.Read(Create(name, zip => {
                string media = revise ? "media/name2.png" : "media/a.png";
                Add(zip, "word/document.xml", "<w:document xmlns:w='w' xmlns:a='a'" + R + ">" +
                    "<w:p><w:r><w:t>製品</w:t></w:r><w:r><w:t>" + (revise ? "　 A" : "A") +
                    "</w:t></w:r></w:p>" + (revise ? "<w:p><w:t>挿入</w:t></w:p>" : "") +
                    "<w:p><w:t>後続</w:t><a:blip r:embed='i'/></w:p>" +
                    "<w:p><w:del><w:t>" + name + "</w:t></w:del></w:p></w:document>");
                Add(zip, "word/_rels/document.xml.rels", "<Relationships>" + Rel(media) + "</Relationships>");
                ImagePart(zip, "word/" + media, changeImage);
                ImagePart(zip, "word/media/orphan.png", revise);
            }));
        }

        static void TestWord()
        {
            var a = Word("旧 版.tmp", false, false);
            var b = Word("新版.docm", true, false);
            var diff = Diff.Compare(a, b, true);
            Check(diff.Count == 1 && diff[0].Before == null && diff[0].After.Value == "挿入",
                  "Word insertion, split runs, ignored spaces, image rename and unreferenced media");
            Check(Diff.Compare(a, b, false).Count == 2, "whitespace opt-in");
            var c = Word("画像.docx", true, true);
            diff = Diff.Compare(a, c, true);
            Check(diff.Count == 2 && diff[1].IsImage, "Word image replacement");
            using (var one = Preview.Load(a.Path, diff[1].Before))
            using (var two = Preview.Load(c.Path, diff[1].After))
            {
                long pixels;
                using (var mask = Preview.Mask(one, two, out pixels))
                    Check(pixels == 1 && mask.GetPixel(3,4).A == 255, "one pixel highlight");
            }
            var marks = Preview.Highlights("4月15日", "4 月25日", true);
            Check(marks[0][2] && marks[1][3] && !marks[1][1] && !marks[1][4], "date change highlight");
            Check(Diff.WithoutSpaces(" A　B\tC\nD\u00a0\u200b") == "ABCD", "Unicode whitespace");
            Check(Diff.WithoutSpaces("= A1 & \"x y\"", true) == "=A1&\"x y\"", "formula literal spaces");
        }

        static string Book(string name, string cells, string shared = "共通")
        {
            return Create(name, zip => {
                Add(zip, "xl/workbook.xml", "<workbook" + R + "><sheet name='工程' r:id='i'/></workbook>");
                Add(zip, "xl/_rels/workbook.xml.rels", "<Relationships>" + Rel("worksheets/s.xml") + "</Relationships>");
                Add(zip, "xl/sharedStrings.xml", "<sst><si><t>" + shared + "</t><rPh><t>ヨミ</t></rPh></si></sst>");
                Add(zip, "xl/worksheets/s.xml", "<worksheet" + R + "><sheetData>" + cells + "</sheetData>" +
                    "<drawing r:id='i'/></worksheet>");
                Add(zip, "xl/worksheets/_rels/s.xml.rels", "<Relationships>" + Rel("../drawings/a.xml") + "</Relationships>");
                Add(zip, "xl/drawings/a.xml", "<drawing" + R + "><twoCellAnchor><from><col>26</col><row>1</row></from>" +
                    "<blip r:embed='i'/></twoCellAnchor></drawing>");
                Add(zip, "xl/drawings/_rels/a.xml.rels", "<Relationships>" + Rel("../media/img.png") + "</Relationships>");
                ImagePart(zip, "xl/media/img.png", name == "b.xlsx");
            });
        }

        static void TestExcel()
        {
            var a = Package.Read(Book("a.xlsx", "<row r='1'><c r='A1' t='s'><v>0</v></c>" +
                "<c r='B1'><v>100</v></c><c r='C1'><f>B1*2</f><v>200</v></c><c r='D1'><v>1</v></c></row>"));
            var b = Package.Read(Book("b.xlsx", "<row r='1'><c r='A1' t='inlineStr'><is><r><t>共</t></r><r><t> 通</t></r></is></c>" +
                "<c r='B1'><v>101</v></c><c r='C1'><f>B1*2</f><v>202</v></c>" +
                "<c r='E1'><f>B1*3</f></c><c r='F1' t='inlineStr'><is><t>　</t></is></c></row>"));
            var d = Diff.Compare(a, b, true);
            Check(d.Count == 4 && d[0].After.Value == "101" && d[0].Before.Location == "B1",
                "Excel numbers, rich strings, phonetics, blank cells and formula cache");
            Check(d[1].After.Formula && d[1].Before == null && d[2].After == null, "formula addition and cell removal");
            Check(d[3].IsImage && d[3].Title.Contains("AA2"), "Excel drawing anchor");
            Check(Diff.Compare(a, b, false).Count == 6, "Excel strict comparison");
            Check(Diff.Compare(a, a, true).Count == 0, "identical documents");
        }

        static Document Slides(string name, bool revised)
        {
            return Package.Read(Create(name, zip => {
                Add(zip, "ppt/presentation.xml", "<ppt" + R + "><sldId r:id='first'/><sldId r:id='next'/></ppt>");
                Add(zip, "ppt/_rels/presentation.xml.rels", "<Relationships>" + Rel("slides/s2.xml","first") +
                    Rel("slides/s1.xml","next") + "</Relationships>");
                Add(zip, "ppt/slides/s1.xml", "<slide><p><t>共通</t></p></slide>");
                Add(zip, "ppt/slides/s2.xml", "<slide" + R + "><p><t>" + name + "</t></p>" +
                    (revised ? "<blip r:embed='i'/>" : "") + "</slide>");
                Add(zip, "ppt/slides/_rels/s2.xml.rels", "<Relationships>" + Rel("../media/x.png") + "</Relationships>");
                ImagePart(zip, "ppt/media/x.png", false);
            }));
        }

        static void TestSlides()
        {
            var a = Slides("a.pptx", false);
            var b = Slides("b.pptx", true);
            var d = Diff.Compare(a, b, true);
            Check(d.Count == 2 && d[0].Section == "スライド 1" && d[1].IsImage && d[1].Before == null,
                "presentation order, text change and image addition");
            Check(Diff.Compare(b, a, true)[1].After == null, "image deletion");
            var original = new Document("", "PowerPoint");
            var inserted = new Document("", "PowerPoint");
            var oldSlide = original.Add("スライド 1");
            oldSlide.SlideId = "256";
            oldSlide.Text.Add(new Item("段落 1", "以前のページ"));
            var first = inserted.Add("スライド 1");
            first.SlideId = "257";
            first.Text.Add(new Item("段落 1", "追加"));
            var second = inserted.Add("スライド 2");
            second.SlideId = "256";
            second.Text.Add(new Item("段落 1", "以前のページ"));
            d = Diff.Compare(original, inserted, true);
            Check(d.Count == 1 && d[0].Before == null && d[0].After.Value == "追加", "slide insertion by ID");
        }

        static void TestErrors()
        {
            bool blocked = false;
            try
            {
                Package.Read(Create("bad.docx", zip =>
                    Add(zip, "word/document.xml", "<!DOCTYPE a [<!ENTITY x 'test'>]><doc>&x;</doc>")));
            }
            catch (System.Xml.XmlException) { blocked = true; }
            Check(blocked, "reject DTD");
            blocked = false;
            try { Package.Read(Create("bad.xls", zip => Add(zip,"unknown","data"))); }
            catch (InvalidDataException) { blocked = true; }
            Check(blocked, "reject unsupported package");
        }

        static void DirectView()
        {
            string[] files = new string[2];
            for (int i = 0; i < files.Length; i++)
            {
                bool revised = i == 1;
                files[i] = Create("direct" + i + ".docx",zip => {
                    Add(zip,"word/document.xml","<document xmlns='w'" + R + "><body>" +
                        "<p><r><rPr><color val='" + (revised ? "FF0000" : "000000") + "'/></rPr>" +
                        "<t>" + (revised ? "A　B" : "AB") + "</t></r></p>" +
                        "<p><r><br type='page'/></r></p>" +
                        "<tbl><tr><tc><p><r><t>" + i + "</t></r></p></tc></tr></tbl>" +
                        "<p><r><drawing><extent cx='1800000' cy='800000'/><blip r:embed='i'/></drawing></r></p>" +
                        "</body></document>");
                    Add(zip,"word/_rels/document.xml.rels","<Relationships>"+Rel("media/a.png")+"</Relationships>");
                    ImagePart(zip,"word/media/a.png",revised);
                });
            }
            using (var s = new RenderSession())
            {
                s.Start(files,System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check(s.Engine == "直接表示" && s.Pages == 2, "direct document opens without exporter");
                using (var p = s.Read(1,true,System.Threading.CancellationToken.None).GetAwaiter().GetResult())
                    Check(p.After.Colors.Count > 0 && p.After.Text.Count == 0, "direct color and space normalization");
                using (var p = s.Read(2,true,System.Threading.CancellationToken.None).GetAwaiter().GetResult())
                    Check(p.After.Text.Count > 0 && p.After.Graphics.Count > 0,
                        "direct second page table and picture");
            }
        }

        static void Benchmark()
        {
            var sheet = new StringBuilder();
            for (int row = 1; row <= 10000; row++)
            {
                sheet.Append("<row r='").Append(row).Append("'>");
                for (int c = 0; c < 10; c++)
                    sheet.Append("<c r='").Append((char)('A'+c)).Append(row).Append("'><v>")
                         .Append((row-1)*10+c).Append("</v></c>");
                sheet.Append("</row>");
            }
            string a = Book("bigA.xlsx", sheet.ToString());
            string b = Book("bigB.xlsx", sheet.Replace(">52004<", ">1234567<").ToString());
            var times = new long[5];
            for (int i = 0; i < times.Length; i++)
            {
                var watch = Stopwatch.StartNew();
                var one = Task.Run(() => Package.Read(a));
                var two = Task.Run(() => Package.Read(b));
                var d = Diff.Compare(one.Result, two.Result, true);
                times[i] = watch.ElapsedMilliseconds;
                Check(d.Count == 1 && d[0].After.Location == "E5201", "100k cells, " + times[i] + " ms");
            }
            Array.Sort(times);
            Console.WriteLine("median = " + times[2] + " ms");
        }

        [STAThread]
        public static void Main(string[] args)
        {
            Program.InstallReader();
            if (args.Length > 0 && args[0] == "--pages") { PageTests.Run(args); return; }
            dir = Path.Combine(Path.GetTempPath(), "OfficeDiff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (Array.IndexOf(args,"--pictures")>=0) { TestPictureIO();TestSharedPictures();Console.WriteLine(passed+" passed");return; }
                if (Array.IndexOf(args,"--stage")>=0) { TestLayouts();TestStaging();return; }
                if (Array.IndexOf(args,"--concurrency")>=0) { TestConcurrency();Console.WriteLine(passed+" passed");return; }
                if (Array.IndexOf(args,"--viewport")>=0) { TestViewport();Console.WriteLine(passed+" passed");return; }
                if (Array.IndexOf(args,"--review")>=0) { TestReview();return; }
                if (Array.IndexOf(args,"--edit")>=0) { TestEdit();return; }
                if (Array.IndexOf(args,"--product")>=0) { TestProduct();Console.WriteLine(passed+" passed");return; }
                TestSpaceModes();
                if (Array.IndexOf(args,"--spaces")>=0) { Console.WriteLine(passed+" passed");return; }
                TestComplex();
                if (Array.IndexOf(args,"--complex")>=0) return;
                TestTables();
                if (Array.IndexOf(args,"--grid")>=0) return;
                TestInsertions();
                TestWordReflow();
                if (Array.IndexOf(args,"--insert")>=0) return;
                TestWord();
                TestExcel();
                TestSlides();
                TestErrors();
                DirectView();
                TestBinaryOffice();
                TestDiagram();
                TestAlignment();
                TestSheetSearch();
                TestPictureIO();
                TestSharedPictures();
                TestRowIndex();
                TestFlows();
                TestEntries();
                TestDifferenceStore();
                TestArt();
                TestLayouts();
                TestStaging();
                if (Array.IndexOf(args, "--ui") >= 0) { TestBackground();TestEdit();TestReview();TestViewport();TestConcurrency();TestProduct(); }
                if (Array.IndexOf(args, "--bench") >= 0) Benchmark();
                Console.WriteLine(passed + " passed");
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
