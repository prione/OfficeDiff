using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Xml;

namespace OfficeDiff
{
    // Historical flat-reader fixtures. This reference implementation is only
    // linked into Tests.exe, never into the viewer or the streaming scan.
    internal sealed partial class Package
    {
        Document doc;
        partial void Warn(string message)
        {
            if (doc!=null && !doc.Warnings.Contains(message)) doc.Warnings.Add(message);
        }
        readonly Dictionary<string, string> hashes = new Dictionary<string, string>();
        public static Document Read(string path)
        {
            using (var package = Open(path))
            {
                package.doc=new Document(path,package.Kind);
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

        static bool IsPicture(XmlReader r)
        {
            return r.LocalName == "blip" || r.LocalName == "imagedata" || r.LocalName == "svgBlip";
        }
    }
}
