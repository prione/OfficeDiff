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
        var buttons=key=="home" ? ((Control[])Get("cards")).Concat(new[]{(Control)Get("open")}).ToArray() :
            ((Control[])Get("edit")).Concat(new[]{"zoom","panel","mask","open"}.Select(k=>(Control)Get(k))).ToArray();
        while(since.ElapsedMilliseconds<90000)
        {
            await Task.Delay(240);
            using(var frame=new Bitmap(window.ClientSize.Width,window.ClientSize.Height))
            using(var output=new MemoryStream())
            {
                using(var g=Graphics.FromImage(frame))g.CopyFromScreen(window.PointToScreen(Point.Empty),Point.Empty,frame.Size);
                if (!buttons.All(b=>CaptionVisible(frame,b))) { last=null;continue; }
                frame.Save(output,System.Drawing.Imaging.ImageFormat.Png);
                var bytes=output.ToArray();
                if (since.ElapsedMilliseconds>=900 && last!=null && last.SequenceEqual(bytes))
                {
                    File.WriteAllBytes("shots/"+key+".png",bytes);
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
        await SaveWhenReady(name);
        Console.WriteLine(name+" "+Get("current")+" "+((Control)Get("zoom")).Text+" "+((TextBox)Get("number")).Text+" "+Get("status"));
    }
    static async Task Test()
    {
        await Wait(Stopwatch.StartNew(),true);
        window.ClientSize=new Size(1320,820);
        string key=config[1];
        if(key!="home") await Snap(key);
        if(key=="stock"){
            ((TextBox)Get("number")).Text="J24";Call("PositionInput");
            await Snap("boundary");
            Call("SetZoom",2);
            await Snap("smaller");
            Call("ViewKey",Keys.Control|Keys.PageDown);
            await Snap("second-sheet");
            window.Location=new Point(30,130);
            ((Button)Get("sheets")).PerformClick();
            await Task.Delay(600);
            await Snap("menu");
        }
        if(key=="home"){
            ((Button)Get("homeButton")).PerformClick();
            await Snap("home");
        }
        if(key=="flow"){
            Call("SetZoom",3);((Button)Get("closePanel")).PerformClick();await Snap("flow-wide");
        }
        if(key=="pages"){
            var sp=Get("spread");
            int step=(int)sp.GetType().GetProperty("PageStep",Flags).GetValue(sp,null);
            sp.GetType().GetMethod("ScrollToPosition",Flags).Invoke(sp,new object[]{new Point(0,step-280),true});
            await Snap("continuous");
        }
        if(key=="word" || key=="ppt" || key=="visio"){
            Call("SetZoom",1);
            await Snap(key+"-zoom");
        }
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
