using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace OfficeDiff
{
    static class PageTests
    {
        public static void Run(string[] args)
        {
            for (int i = 1; i < args.Length; i += 3)
            {
                string[] files = { args[i], args[i+1] };
                string expect = args[i+2];
                using (var session = new RenderSession())
                {
                    var watch = Stopwatch.StartNew();
                    var token = CancellationToken.None;
                    session.Start(files,token).GetAwaiter().GetResult();
                    using (var pair = session.Read(1,true,token).GetAwaiter().GetResult())
                    {
                        var m = pair.After;
                        Console.WriteLine("{0} {1} / {2} pages, {3} ms. text={4}, colors={5}, shapes={6}",
                            session.Kind, Path.GetFileName(files[0]), session.Pages, watch.ElapsedMilliseconds,
                            m.Text.Count,m.Colors.Count,m.Graphics.Count);
                        if (expect.Contains("T") && m.Text.Count == 0 && pair.Before.Text.Count == 0 ||
                            expect.Contains("C") && m.Colors.Count == 0 ||
                            expect.Contains("G") && m.Graphics.Count == 0 ||
                            (expect.Contains("S") || expect == "=") && pair.Changed)
                            throw new Exception("Unexpected changes, expected " + expect);
                        if (expect.Contains("S"))
                        {
                            pair.Compare(false);
                            if (!pair.Changed) throw new Exception("Missing spaces");
                        }
                    }
                    if (session.Pages > 1)
                    {
                        watch.Restart();
                        using (var pair = session.Read(2,true,token).GetAwaiter().GetResult())
                            Console.WriteLine("Second page: " + watch.ElapsedMilliseconds + " ms");
                    }
                    watch.Restart();
                    using (var pair = session.Read(1,true,token).GetAwaiter().GetResult())
                        Console.WriteLine("Return to first: " + watch.ElapsedMilliseconds + " ms");
                }
            }
        }
    }
}
