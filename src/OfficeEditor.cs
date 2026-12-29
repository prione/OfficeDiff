using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace OfficeDiff
{
    internal static class OfficeEditor
    {
        public static string ProgramFor(string path)
        {
            if (String.IsNullOrEmpty(path) || path[0]=='\0') return null;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".xlsx": case ".xlsm": case ".xls": return "EXCEL.EXE";
                case ".docx": case ".docm": case ".doc": return "WINWORD.EXE";
                case ".pptx": case ".pptm": case ".ppt": return "POWERPNT.EXE";
                case ".vsdx": case ".vsdm": case ".vsd": return "VISIO.EXE";
                default: return null;
            }
        }

        // Launch only the installed desktop application, even when Windows
        // associates the extension with a previewer or OfficeDiff itself.
        static string InstalledPath(string program)
        {
            foreach (var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            foreach (var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
            using (var root=RegistryKey.OpenBaseKey(hive,view))
            using (var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+program))
            {
                string path=key==null ? null : key.GetValue(null) as string;
                if (String.IsNullOrEmpty(path)) continue;
                path=path.Trim().Trim('"');
                if (Path.IsPathRooted(path) && String.Equals(Path.GetFileName(path),program,StringComparison.OrdinalIgnoreCase)
                    && File.Exists(path)) return path;
            }
            foreach (var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86})
            foreach (string sub in new[]{@"root\Office16","Office16","Office15","Office14"})
            {
                string root=Environment.GetFolderPath(folder);
                if (String.IsNullOrEmpty(root)) continue;
                string path=Path.Combine(root,"Microsoft Office",sub,program);
                if (File.Exists(path)) return path;
            }
            throw new FileNotFoundException(program+" が見つかりません。編集には対応するデスクトップ版 Office または Visio が必要です。");
        }

        public static void Open(string path)
        {
            string program=ProgramFor(path);
            if (program==null || Environment.OSVersion.Platform!=PlatformID.Win32NT)
                throw new NotSupportedException("編集には Windows 版 Office または Visio が必要です。");
            string exe=InstalledPath(program);
            using (var process=Process.Start(new ProcessStartInfo(exe,"\""+Path.GetFullPath(path)+"\"") {
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe) })) { }
        }
    }
}
