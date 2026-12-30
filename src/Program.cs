using System;
using System.Drawing;
using System.Reflection;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: AssemblyTitle("OfficeDiff")]
[assembly: AssemblyProduct("OfficeDiff")]
[assembly: AssemblyVersion("4.6.8.0")]

namespace OfficeDiff
{
    static class Program
    {
        public static Stream Resource(string name)
        {
            var stream=typeof(Program).Assembly.GetManifestResourceStream(name);
            if (stream==null) throw new InvalidDataException("リソースを読み込めません。"+name);
            return stream;
        }

        // The only non-framework assembly is embedded, and is needed for
        // compound files only. No installation or extraction on first use.
        static readonly Lazy<Assembly> reader=new Lazy<Assembly>(delegate {
            using (var data=Resource("legacy.deflate"))
            using (var zip=new DeflateStream(data,CompressionMode.Decompress))
            using (var dll=new MemoryStream(1372160))
            {
                zip.CopyTo(dll);
                return Assembly.Load(dll.ToArray());
            }
        });

        internal static void InstallReader()
        {
            AppDomain.CurrentDomain.AssemblyResolve+=delegate(object sender,ResolveEventArgs args) {
                return new AssemblyName(args.Name).Name=="OfficeDiff.Legacy" ? reader.Value : null;
            };
        }
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        public static void Main(string[] args)
        {
            InstallReader();
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware();
            using (var form=CreateWindow(args)) Application.Run(form);
        }

        // Keep startup temporaries out of the message loop's long-lived
        // stack frame. In particular, Launch owns the initial task and session.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static MainWindow CreateWindow(string[] args)
        {
            // Let document parsing overlap form construction. On Mono, give
            // the UI exclusive access while the native font cache initializes.
            lock (Style.TextGate)
            {
                var launch=args.Length>=2 ? new MainWindow.Launch(args) : null;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) Style.Scale = Math.Max(1,g.DpiX / 96f);
                return new MainWindow(args,launch);
            }
        }
    }
}
