using System;
using System.Collections.Generic;
using System.Xml;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        readonly Dictionary<int, string> cellPictures = new Dictionary<int, string>();

        // Excel "Place in Cell": vm is a 1-based valueMetadata index. Its
        // record points to futureMetadata, then a rich value, then a relationship.
        void ReadCellPictures()
        {
            const string rel = "xl/richData/richValueRel.xml";
            const string values = "xl/richData/rdrichvalue.xml";
            const string schema = "xl/richData/rdrichvaluestructure.xml";
            const string meta = "xl/metadata.xml";
            if (zip.GetEntry(rel) == null) return;
            var files = new List<string>();
            using (var r = Reader(rel))
                while (r.Read())
                    if (r.NodeType == XmlNodeType.Element && r.LocalName == "rel")
                        files.Add(Resolve(rel, RelId(r)));

            var fields = new List<int>();
            int field = 0;
            using (var r = Reader(schema))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    if (r.LocalName == "s") { fields.Add(-1); field = 0; }
                    if (r.LocalName == "k")
                    {
                        if (r["n"] == "_rvRel:LocalImageIdentifier") fields[fields.Count - 1] = field;
                        field++;
                    }
                }
            var pictures = new List<string>();
            int key = -1;
            using (var r = Reader(values))
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    if (r.LocalName == "rv")
                    {
                        field = 0;
                        key = fields[Int32.Parse(r["s"] ?? "0")];
                        pictures.Add(null);
                    }
                    if (r.LocalName == "v" && field++ == key)
                        pictures[pictures.Count - 1] = files[Int32.Parse(r.ReadString())];
                }

            int type = 0, richType = -1, index = 0;
            bool future = false, value = false;
            var mapping = new List<int>();
            using (var r = Reader(meta))
                while (r.Read())
                {
                    if (r.NodeType == XmlNodeType.EndElement)
                    {
                        if (r.LocalName == "futureMetadata") future = false;
                        if (r.LocalName == "valueMetadata") value = false;
                    }
                    if (r.NodeType != XmlNodeType.Element) continue;
                    switch (r.LocalName)
                    {
                        case "metadataType":
                            type++;
                            if (r["name"] == "XLRICHVALUE") richType = type;
                            break;
                        case "futureMetadata": future = r["name"] == "XLRICHVALUE"; break;
                        case "rvb": if (future) mapping.Add(Int32.Parse(r["i"])); break;
                        case "valueMetadata": value = true; break;
                        case "bk": if (value) index++; break;
                        case "rc":
                            if (value && Int32.Parse(r["t"]) == richType)
                            {
                                var file = pictures[mapping[Int32.Parse(r["v"])]];
                                if (file != null) cellPictures[index] = file;
                            }
                            break;
                    }
                }
            if (cellPictures.Count == 0) Warn("セル内画像の参照を確認できませんでした。");
        }
    }
}
