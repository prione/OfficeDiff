using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

// Test-only probe. No collection or waiting is added to the viewer.
class Retention
{
    static Type api;
    static readonly List<WeakReference> sessions=new List<WeakReference>();
    static readonly List<WeakReference> pages=new List<WeakReference>();
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Open(string ext)
    {
        using(var s=(IDisposable)Activator.CreateInstance(api))
        {
            sessions.Add(new WeakReference(s));
            var t=(Task)api.GetMethod("OpenFirst").Invoke(s,new object[]{
                new[]{"data/base."+ext,"data/mix."+ext}, true,CancellationToken.None});
            t.GetAwaiter().GetResult();
            using(var page=(IDisposable)t.GetType().GetProperty("Result").GetValue(t,null))
            {
                pages.Add(new WeakReference(page));
            }
        }
    }
    static void Batch()
    {
        foreach(var ext in new[]{"xlsx","docx","pptx","vsdx","xls","doc","ppt","vsd"}) Open(ext);
    }

    static void Main(string[] args)
    {
        var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        asm.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        api=asm.GetType("OfficeDiff.RenderSession");
        for(int i=1;i<=5;i++)
        {
            // Make the lifetime of the caller's stack explicit on Mono.
            if(args.Length>1 && args[1]=="direct") Batch();
            else
            {
                var caller=new Thread(Batch);
                caller.Start();
                caller.Join();
            }
            Thread.Sleep(500);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            for(int j=0;j<pages.Count;j++)
                if (pages[j].IsAlive) Console.WriteLine("  pair still reachable at open "+(j+1));
            var p=Process.GetCurrentProcess();
            Console.WriteLine("opens={0} sessionRefs={1} pairRefs={2} managedKiB={3} rssKiB={4}",sessions.Count,
                sessions.Count(x=>x.IsAlive),pages.Count(x=>x.IsAlive),GC.GetTotalMemory(false)/1024,p.WorkingSet64/1024);
        }
        if (sessions.Any(x=>x.IsAlive) || pages.Any(x=>x.IsAlive)) throw new Exception("Reference remains");
        Console.WriteLine("PASS release of 40 sessions and first-page pairs");
    }
}
