using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;

namespace OfficeDiff
{
    // Read parts directly from the package. Never extract files or follow external URIs.
    internal sealed partial class Package
    {
        const long MaxPart = 256L << 20;
        readonly ZipArchive zip;
        readonly Document doc;
        readonly Dictionary<string, Dictionary<string, string>> links =
            new Dictionary<string, Dictionary<string, string>>();
        readonly Dictionary<string, string> hashes = new Dictionary<string, string>();
        long remaining = 1024L << 20;

        Package(ZipArchive zip, Document document) { this.zip = zip; doc = document; }

        internal string Kind { get { return doc.Kind; } }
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
            if (kind != null) return new Package(archive,new Document(path,kind));
            archive.Dispose();
            throw new InvalidDataException("対象の Office 文書が見つかりません。");
        }

        public static Document Read(string path)
        {
            using (var package = Open(path))
            {
                if (package.Kind == "Word") package.Word();
                else if (package.Kind == "Excel") package.Excel();
                else if (package.Kind == "PowerPoint") package.PowerPoint();
                else throw new NotSupportedException("Visio は「直接表示」を選んでください。");
                return package.doc;
            }
        }

        public static byte[] ImageBytes(string path, Item image)
        {
            using (var package = Open(path))
            {
                if (image.ImagePath.StartsWith("xls:",StringComparison.Ordinal))
                {
                    var key = image.ImagePath.Split(':');
                    var data = package.placed[key[2]][Int32.Parse(key[1])].Bytes;
                    using (var sha = SHA256.Create())
                        if (Convert.ToBase64String(sha.ComputeHash(data)) != image.Value)
                            throw new IOException("ファイルが更新されました。もう一度比較してください。");
                    return data;
                }
                var e = package.zip.GetEntry(image.ImagePath);
                if (e == null || e.Length > MaxPart) throw new InvalidDataException("画像を再取得できません。");
                var bytes = new byte[(int)e.Length];
                using (var input = e.Open())
                {
                    int pos = 0, n;
                    while (pos < bytes.Length && (n = input.Read(bytes, pos, bytes.Length - pos)) > 0) pos += n;
                    if (pos != bytes.Length) throw new EndOfStreamException();
                }
                using (var sha = SHA256.Create())
                    if (Convert.ToBase64String(sha.ComputeHash(bytes)) != image.Value)
                        throw new IOException("ファイルが更新されました。もう一度比較してください。");
                return bytes;
            }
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

        void Picture(XmlReader r, string part, Section section, string location)
        {
            string id = RelId(r, r.LocalName == "imagedata" || r.LocalName == "picture" ? "id" : "embed");
            if (id == null)
            {
                if (RelId(r, "link") != null) Warn("外部リンク画像は比較対象外です。");
                return;
            }
            Picture(Resolve(part, id), section, location);
        }

        void Picture(string path, Section section, string location)
        {
            string hash;
            if (!hashes.TryGetValue(path, out hash))
            {
                var entry = Entry(path);
                using (var input = entry.Open())
                using (var sha = SHA256.Create())
                    hash = Convert.ToBase64String(sha.ComputeHash(input));
                hashes.Add(path, hash);
            }
            string label = (location.Length > 0 ? location + "  " : "") + "画像 " + (section.Images.Count + 1);
            section.Images.Add(new Item(label, hash, path));
        }

        void Warn(string message)
        {
            if (!doc.Warnings.Contains(message)) doc.Warnings.Add(message);
        }

        // Consume the element including its descendants, leaving the cursor on its end.
        static void SkipTree(XmlReader r)
        {
            if (!r.IsEmptyElement)
            {
                int depth = r.Depth;
                while (r.Read() && r.Depth > depth) {}
            }
        }

        static bool IsPicture(XmlReader r)
        {
            return r.LocalName == "blip" || r.LocalName == "imagedata" || r.LocalName == "svgBlip";
        }
    }
}
