using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

class RetentionCaller
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Measure(Assembly test, string app)
    {
        try
        {
            test.EntryPoint.Invoke(null, new object[] { new[] { app } });
        }
        catch(TargetInvocationException ex)
        {
            if(ex.InnerException == null || ex.InnerException.Message != "Reference remains") throw;
            Console.WriteLine("Original diagnostic found surviving references inside Main");
        }
    }
    static List<WeakReference> List(Assembly test, string name)
    {
        return (List<WeakReference>)test.GetType("Retention").GetField(name,
            BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    }
    static void Report(Assembly test, string label)
    {
        var pages=List(test,"pages");
        var sessions=List(test,"sessions");
        if(pages.Count!=40 || sessions.Count!=40) throw new Exception("Incomplete trial");
        Console.WriteLine("{0} sessionRefs={1} pairRefs={2} opens={3}",label,
            sessions.Count(x=>x.IsAlive),pages.Count(x=>x.IsAlive),
            String.Join(",",Enumerable.Range(1,pages.Count).Where(i=>pages[i-1].IsAlive)));
    }
    static void Main(string[] args)
    {
        var test=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        Console.WriteLine(args[1]);
        Measure(test,args[1]);
        Report(test,"After return");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Report(test,"After collection");
        if(List(test,"sessions").Any(x=>x.IsAlive) || List(test,"pages").Any(x=>x.IsAlive))
            throw new Exception("Reference remains after unwinding caller");
        Console.WriteLine("PASS release after returning from initial diagnostic");
    }
}
