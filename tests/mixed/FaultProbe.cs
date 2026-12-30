using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;

// Runs against the actual distributed assembly, without an Office installation.
class FaultProbe
{
    static Type api;
    static void Open(string[] files,string condition,Type error)
    {
        using(var s=(IDisposable)Activator.CreateInstance(api))
        {
            Exception failure=null;
            try
            {
                var t=(Task<int>)api.GetMethod("Start").Invoke(s,new object[]{files,CancellationToken.None});
                if(t.GetAwaiter().GetResult()<1)throw new Exception("no pages");
            }
            catch(Exception ex){failure=ex.GetBaseException();}
            if(error!=null && (failure==null || !error.IsAssignableFrom(failure.GetType()))) throw new Exception(condition+" failed "+(failure==null ? "success" : failure.GetType().Name));
            if(error==null && failure!=null)throw failure;
            Console.WriteLine("PASS "+condition+" "+(failure==null?"readable":failure.GetType().Name));
        }
    }

    static void Main(string[] args)
    {
        var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        assembly.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        api=assembly.GetType("OfficeDiff.RenderSession");
        var ok=new[]{"data/base.xlsx","data/mix.xlsx"};
        Open(new[]{ok[0],"forbidden.xlsx"},"permission",typeof(UnauthorizedAccessException));
        Open(new[]{ok[0],"absent.xlsx"},"missing file",typeof(FileNotFoundException));
        Open(new[]{ok[0],"broken.xlsx"},"incomplete",typeof(InvalidDataException));
        Open(new[]{ok[0],"data/base.docx"},"mixed apps",typeof(InvalidOperationException));
        Open(ok,"recovered after errors",null);
    }
}
