using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Xml;

namespace OfficeDiff
{
    // Read parts directly from the package. Never extract files or follow external URIs.
    internal sealed partial class Package
    {
        const long MaxPart = 256L << 20;
        readonly ZipArchive zip;
        readonly Dictionary<string, Dictionary<string, string>> links =
            new Dictionary<string, Dictionary<string, string>>();
        long remaining = 1024L << 20;

        Package(ZipArchive zip, string kind) { this.zip = zip; Kind=kind; }

        internal string Kind { get;private set; }
        internal bool IsBinary { get; private set; }

        // The legacy converter has process-wide mapping state.
        static readonly object binaryLock=new object();
        static Package Open(string path,bool direct = false)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                int marker = file.ReadByte();
                file.Position = 0;
                if (marker == 0xd0)
                {
                    using (file)
                    {
                        Package package;
                        lock (binaryLock) package = Binary(path,file,direct);
                        package.IsBinary = true;
                        return package;
                    }
                }
                return Archive(path,file);
            }
            catch { file.Dispose(); throw; }
        }

        static Package Archive(string path,Stream stream)
        {
            var archive = new ZipArchive(stream,ZipArchiveMode.Read);
            string kind = archive.GetEntry("word/document.xml") != null ? "Word" :
                          archive.GetEntry("xl/workbook.xml") != null ? "Excel" :
                          archive.GetEntry("ppt/presentation.xml") != null ? "PowerPoint" :
                          archive.GetEntry("visio/pages/pages.xml") != null ? "Visio" : null;
            if (kind != null) return new Package(archive,kind);
            archive.Dispose();
            throw new InvalidDataException("対象の Office 文書が見つかりません。");
        }

        ZipArchiveEntry Entry(string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null) throw new InvalidDataException(name + " が見つかりません。");
            if (entry.Length > MaxPart || (remaining -= entry.Length) < 0)
                throw new InvalidDataException("展開サイズが読み込み上限を超えています。");
            return entry;
        }

        XmlReader Reader(string part)
        {
            return XmlReader.Create(Entry(part).Open(), new XmlReaderSettings {
                CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxPart, IgnoreComments = true
            });
        }

        static string RelId(XmlReader r, string attribute = "id")
        {
            return r.GetAttribute(attribute, "http://schemas.openxmlformats.org/officeDocument/2006/relationships")
                ?? r.GetAttribute(attribute, "http://purl.oclc.org/ooxml/officeDocument/relationships");
        }

        Dictionary<string, string> Links(string part)
        {
            Dictionary<string, string> result;
            if (links.TryGetValue(part, out result)) return result;
            links.Add(part, result = new Dictionary<string, string>());
            int cut = part.LastIndexOf('/') + 1;
            string rels = part.Substring(0, cut) + "_rels/" + part.Substring(cut) + ".rels";
            if (zip.GetEntry(rels) == null) return result;
            using (var r = Reader(rels))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element || r.LocalName != "Relationship") continue;
                    if (r["TargetMode"] == "External") continue;
                    Uri target;
                    string path = r["Target"];
                    if (String.IsNullOrEmpty(path) || !Uri.TryCreate(new Uri("https://package.invalid/" + part), path, out target) ||
                        target.Host != "package.invalid") continue;
                    // Some legacy parts keep a literal folder/../ segment in both
                    // the ZIP member name and its absolute package relationship.
                    string raw = path.TrimStart('/');
                    string location = path.StartsWith("/") && zip.GetEntry(raw) != null
                        ? raw : target.AbsolutePath.TrimStart('/');
                    result[r["Id"]] = zip.GetEntry(location) != null ? location : Uri.UnescapeDataString(location);
                }
            return result;
        }

        string Resolve(string part, string id)
        {
            string target;
            if (id == null || !Links(part).TryGetValue(id, out target))
                throw new InvalidDataException("参照を解決できません。 " + part + " " + id);
            return target;
        }

        // The reference reader collects diagnostics for its own assertions.
        partial void Warn(string message);

        // Consume the element including its descendants, leaving the cursor on its end.
        static void SkipTree(XmlReader r)
        {
            if (!r.IsEmptyElement)
            {
                int depth = r.Depth;
                while (r.Read() && r.Depth > depth) {}
            }
        }

    }
}
