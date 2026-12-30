using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Linq;

class Contents
{
    static void Main(string[] args)
    {
        var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var root=args[1];
        if (assembly.GetName().Version.ToString()!="4.6.8.0" || assembly.EntryPoint.DeclaringType.Name!="Program") throw new InvalidDataException();
        foreach(var r in assembly.GetReferencedAssemblies())
        {
            if(!new[]{"mscorlib","System","System.Core","System.Drawing","System.IO.Compression","System.Windows.Forms","System.Xml","System.Xml.Linq","OfficeDiff.Legacy"}.Contains(r.Name))
                throw new Exception("unexpected reference "+r.Name);
            Console.WriteLine("PASS reference "+r.Name);
        }
        string[] names={"legacy.deflate","legacy.txt","left.xlsx","right.xlsx"};
        string[] files={"lib/OfficeDiff.Legacy.dll","lib/b2xtranslator-LICENSE.txt","assets/samples/変更前.xlsx","assets/samples/変更後.xlsx"};
        if (assembly.GetManifestResourceNames().Length!=names.Length) throw new InvalidDataException("resource count");
        for(int i=0;i<names.Length;i++)
        {
            using(var resource=assembly.GetManifestResourceStream(names[i]))
            using(var input=i==0 ? (Stream)new DeflateStream(resource,CompressionMode.Decompress) : resource)
            using(var copy=new MemoryStream())
            {
                input.CopyTo(copy);
                if (!copy.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(root,files[i])))) throw new InvalidDataException(names[i]);
                Console.WriteLine("PASS embedded "+names[i]+" "+copy.Length);
            }
        }
    }
}
