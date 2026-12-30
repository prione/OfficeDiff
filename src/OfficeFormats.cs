using System;
using System.IO;
using System.Linq;

namespace OfficeDiff
{
    // File dialogs and editor dispatch share this table. Opening for
    // comparison still uses the document contents, even for SVN temp files.
    internal sealed class OfficeFormat
    {
        internal readonly string Kind, Program;
        readonly string[] extensions;
        OfficeFormat(string kind,string program,params string[] names)
        {
            Kind=kind;Program=program;extensions=names;
        }
        static readonly OfficeFormat[] formats={
            new OfficeFormat("Word","WINWORD.EXE",".docx",".docm",".doc"),
            new OfficeFormat("Excel","EXCEL.EXE",".xlsx",".xlsm",".xls"),
            new OfficeFormat("PowerPoint","POWERPNT.EXE",".pptx",".pptm",".ppt"),
            new OfficeFormat("Visio","VISIO.EXE",".vsdx",".vsdm",".vsd")
        };
        internal static readonly string Filter="Office / Visio|"+
            String.Join(";",formats.SelectMany(f=>f.extensions).Select(e=>"*"+e))+"|すべてのファイル|*.*";

        internal static OfficeFormat ForPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path[0]=='\0') return null;
            string ext=Path.GetExtension(path);
            return formats.FirstOrDefault(f=>f.extensions.Contains(ext,StringComparer.OrdinalIgnoreCase));
        }
    }
}
