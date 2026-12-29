using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using b2xtranslator.StructuredStorage.Reader;
using b2xtranslator.OpenXmlLib;
using b2xtranslator.OpenXmlLib.WordprocessingML;
using b2xtranslator.OpenXmlLib.SpreadsheetML;
using b2xtranslator.OpenXmlLib.PresentationML;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        // Only compound files load the binary reader. Never decide from an SVN
        // temp name, which may have no extension or a misleading one.
        static Package Binary(string path, Stream source,bool direct)
        {
            var thread = Thread.CurrentThread;
            var previous = thread.CurrentCulture;
            try
            {
                thread.CurrentCulture = CultureInfo.InvariantCulture;
                // Compound storage seeks back to a sector for many tiny fields.
                // Bound the read-ahead buffer for larger legacy documents.
                if (source.Length <= 32L*1024*1024)
                {
                    var memory = new MemoryStream((int)source.Length);
                    source.CopyTo(memory);
                    memory.Position=0;
                    source=memory;
                }
                using (var reader = new StructuredStorageReader(source))
                {
                    var roots = reader.FullNameOfAllStreamEntries.Select(n => n.TrimStart('\\')).ToArray();
                    if (roots.Contains("EncryptedPackage"))
                        throw new NotSupportedException("パスワード保護された文書には対応していません。");
                    if (roots.Contains("VisioDocument"))
                    {
                        var diagram = new Package(null,new Document(path,"Visio"));
                        using (var data = reader.GetStream("VisioDocument"))
                            diagram.ReadBinaryVisio(data);
                        return diagram;
                    }

                    // Word and PowerPoint close the target themselves. Excel requires
                    // the caller to finish it. All output stays in the process.
                    var buffer = new MemoryStream();
                    var indexed = new System.Collections.Generic.Dictionary<string,IndexedSheet>();
                    try
                    {
                        const OpenXmlPackage.DocumentType type = OpenXmlPackage.DocumentType.Document;
                        if (roots.Contains("Workbook") || roots.Contains("Book"))
                        {
                            var book = new b2xtranslator.Spreadsheet.XlsFileFormat.XlsDocument(reader);
                            if (direct) IndexValues(book,indexed);
                            using (var target = SpreadsheetDocument.Create("data.xlsx",type))
                            {
                                target.Output = buffer;
                                b2xtranslator.SpreadsheetMLMapping.Converter.Convert(book,target);
                            }
                        }
                        else if (roots.Contains("WordDocument"))
                        {
                            var doc = new b2xtranslator.DocFileFormat.WordDocument(reader);
                            var target = WordprocessingDocument.Create("data.docx",type);
                            target.Output = buffer;
                            // b2xtranslator holds the textbox story cursor in a static field. Conversion is serialized.
                            b2xtranslator.WordprocessingMLMapping.TextboxMapping.TextboxCount = 0;
                            b2xtranslator.WordprocessingMLMapping.Converter.Convert(doc,target);
                        }
                        else if (roots.Contains("PowerPoint Document"))
                        {
                            var slides = new b2xtranslator.PptFileFormat.PowerpointDocument(reader);
                            var target = PresentationDocument.Create("data.pptx",type);
                            target.Output = buffer;
                            b2xtranslator.PresentationMLMapping.Converter.Convert(slides,target);
                        }
                        else throw new InvalidDataException("対応する旧形式の文書が見つかりません。");
                        buffer.Position = 0;
                        var result = Archive(path,buffer);
                        result.indexedSheets = indexed;
                        if (result.Kind == "Excel")
                            using (var workbook = reader.GetStream(roots.Contains("Workbook") ? "Workbook" : "Book"))
                                result.WorkbookPictures(workbook);
                        return result;
                    }
                    catch { buffer.Dispose(); throw; }
                }
            }
            catch (NotSupportedException) { throw; }
            catch (Exception e)
            {
                throw new InvalidDataException(Path.GetFileName(path) +
                    " の旧形式を読み込めません。Office 97–2003 形式、破損、パスワード保護をご確認ください。",e);
            }
            finally { thread.CurrentCulture = previous; }
        }
    }
}
