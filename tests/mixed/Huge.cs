using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

// Observes the actual WinForms comparison window in the specified portable build.
// Navigation goes through its normal UI handlers, with a single pair open at a time.
class Gui
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static Form window;
    static object Get(string key,object instance=null)
    {
        var o=instance??window;
        return o.GetType().GetField(key,Flags).GetValue(o);
    }
    static void Call(string name,params object[] args)
    {
        window.GetType().GetMethod(name,Flags).Invoke(window,args);
    }
    static void Verify(bool ok,string message) { if (!ok) throw new Exception(message); }
    static bool Busy {get {return (bool)Get("busy");}}
    static async Task Wait(Stopwatch t,bool waitScan)
    {
        while (Busy || (waitScan && Get("scan")!=null))
        {
            if(t.Elapsed.TotalSeconds>600) throw new TimeoutException(window.Text);
            await Task.Delay(10);
        }
        window.Update();
        ((Control)Get("spread")).Update();
        ((Control)Get("list")).Update();
    }
    // The operation can finish before all child windows have painted.
    // Observe the screen without forcing the form or its buttons to redraw.
    static bool CaptionVisible(Bitmap frame, Control button)
    {
        if (!button.Visible) return false;
        var origin=window.PointToClient(button.PointToScreen(Point.Empty));
        int ink=0;
        for(int y=6;y<button.Height-6;y+=2)
            for(int x=button.Width/3;x<button.Width-6;x+=2)
            {
                var pixel=frame.GetPixel(origin.X+x,origin.Y+y);
                if (pixel.G<195 && ++ink>=4) return true;
            }
        return false;
    }
    static async Task SaveWhenReady(string key)
    {
        var since=Stopwatch.StartNew();
        byte[] last=null;
        var buttons=((Control[])Get("edit")).Concat(new[]{"zoom","panel","mask","open"}.Select(k=>(Control)Get(k))).ToArray();
        while(since.ElapsedMilliseconds<90000)
        {
            await Task.Delay(160);
            using(var frame=new Bitmap(window.ClientSize.Width,window.ClientSize.Height))
            using(var output=new MemoryStream())
            {
                using(var g=Graphics.FromImage(frame))g.CopyFromScreen(window.PointToScreen(Point.Empty),Point.Empty,frame.Size);
                if (!buttons.All(b=>CaptionVisible(frame,b))) { last=null;continue; }
                frame.Save(output,System.Drawing.Imaging.ImageFormat.Png);
                var bytes=output.ToArray();
                if (last!=null && last.SequenceEqual(bytes))
                {
                    File.WriteAllBytes("shots/ui-"+key+".png",bytes);
                    return;
                }
                last=bytes;
            }
        }
        throw new TimeoutException("Incomplete or unstable comparison screen: "+key);
    }

    static string[] config;

    static async Task Snap(string name)
    {
        var sw=Stopwatch.StartNew();
        await Wait(sw,true);
        while(Get("reading",Get("spread"))!=null) { await Task.Delay(25);if(sw.Elapsed.TotalSeconds>90)throw new TimeoutException(); }
        await Task.Delay(400);
        window.Update();
        using(var frame=new Bitmap(window.ClientSize.Width,window.ClientSize.Height))
        {
            using(var g=Graphics.FromImage(frame))g.CopyFromScreen(window.PointToScreen(Point.Empty),Point.Empty,frame.Size);
            frame.Save("shots/"+name+".png",System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine(name+" "+Get("current")+" "+((Control)Get("zoom")).Text+" "+((TextBox)Get("number")).Text+" "+Get("status"));
    }

    static async Task Test()
    {
        var sw=Stopwatch.StartNew();
        while(Busy || Get("indexJob")!=null || (int)Get("pages")==0)
        {
            if(sw.Elapsed.TotalMinutes>10)throw new TimeoutException("opening");
            await Task.Delay(10);
        }
        var start=sw.ElapsedMilliseconds;
        var sp=Get("spread");
        var fail=Get("failed",sp);
        Console.WriteLine(config[1]+" ready "+start+" ms ranges="+Get("pages")+" scanning="+(Get("scan")!=null));
        ((TextBox)Get("number")).Text=config[4];Call("PositionInput");
        while(Get("reading",sp)!=null) { await Task.Delay(10);if(sw.Elapsed.TotalMinutes>10)throw new TimeoutException("jump"); }
        ((Control)sp).Update();
        var after=sw.ElapsedMilliseconds;
        var last=(Point)sp.GetType().GetProperty("LastCell",Flags).GetValue(sp,null);
        Console.WriteLine("jump "+(after-start)+" ms last visible="+last+" current="+Get("current")+" status="+Get("status"));
        Verify((int)fail.GetType().GetProperty("Count").GetValue(fail,null)==0,"failed range");
        Verify(last.Y>=(config[1]=="sparse" ? 1048575 : 99999) && last.X>=(config[1]=="sparse" ? 16383 : 49),"end not visible");
        ((Button)Get("closePanel")).PerformClick();
        await Wait(sw,true);
        Verify(!(bool)Get("scanFailed") && (int)Get("through")==(int)Get("pages"),"scan failed");
        var list=Get("Rows",Get("list"));
        int count=(int)list.GetType().GetProperty("Count").GetValue(list,null);
        Console.WriteLine("complete "+sw.ElapsedMilliseconds+" ms count="+count+" peakRSS="+Process.GetCurrentProcess().PeakWorkingSet64);
        var item=list.GetType().GetProperty("Item").GetValue(list,new object[]{count-1});
        Call("Jump",item);await Wait(sw,false);
        Verify((int)Get("current")== (int)Get("Page",item),"jump to last");
        ((Button)Get("panel")).PerformClick();
        await Snap(config[1]);
        Console.WriteLine("PASS "+Get("Location",item)+" "+Get("Detail",item));
    }
    [STAThread]static void Main(string[] args)
    {
        config=args;
        var asm=Assembly.LoadFrom(Path.GetFullPath("run/OfficeDiff-"+args[0]+"-Windows-x64.exe"));
        var timer=new Timer{Interval=25};
        timer.Tick+=async delegate{
            if(Application.OpenForms.Count==0)return;
            timer.Stop();window=Application.OpenForms[0];
            try { await Test(); }
            catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
            finally{window.Close();}
        };
        timer.Start();
        asm.EntryPoint.Invoke(null,new object[]{new string[]{Path.GetFullPath(args[2]),Path.GetFullPath(args[3])}});
    }
}
