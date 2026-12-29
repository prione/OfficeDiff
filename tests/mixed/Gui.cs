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
        while(since.ElapsedMilliseconds<60000)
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
    static async Task Test()
    {
        await Wait(Stopwatch.StartNew(),true);
        window.ClientSize=new Size(1320,820);
        ((Button)Get("closePanel")).PerformClick();
        string[] pairs={"xlsx","xls","pptx","ppt","docx","vsd","vsdx","xls-xlsx","doc"};
        foreach(var pair in pairs)
        {
            Call("Home");
            string a=pair.Split('-')[0],b=pair.Split('-').Last();
            string[] files=new[]{"base."+a,(a==b?"mix.":"base.")+b};
            string[] paths=files.Select(f=>Path.GetFullPath("data/"+f)).ToArray();
            await Task.Delay(60);
            Verify(!(bool)Get("showRail"),"panel hidden");
            Call("AcceptFiles",paths,-1);
            await Wait(Stopwatch.StartNew(),true);
            Verify((int)Get("pages")==(int)Get("through") && !(bool)Get("scanFailed"), "scan failed");
            var list=Get("Rows",Get("list"));
            int before=(int)list.GetType().GetProperty("Total").GetValue(list,null);
            ((Button)Get("panel")).PerformClick();window.Update();
            int count=(int)list.GetType().GetProperty("Count").GetValue(list,null);
            Verify(count==before && count==(a==b ? 6 : 0),"wrong list or scan count");
            var targets=Enumerable.Range(0,count).Select(i=>list.GetType().GetProperty("Item").GetValue(list,new object[]{i})).ToArray();
            var item=targets.FirstOrDefault(x=>((string)Get("Detail",x)).Contains("却下"))??targets.LastOrDefault();
            foreach (var target in targets.OrderBy(t=>t==item ? 1 : 0))
            {
                Call("Jump",target);
                await Wait(Stopwatch.StartNew(),false);
                Verify(Object.ReferenceEquals(Get("Selection",Get("spread")),target) && (int)Get("current")== (int)Get("Page",target),"jump failed");
            }
            await SaveWhenReady(pair);
            Console.WriteLine(pair+"\t"+before+"\t"+count+"\t"+(item==null?"empty":"selected")+"\t"+Get("through"));
            ((Button)Get("closePanel")).PerformClick();
        }
    }
    [STAThread]static void Main()
    {
        var asm=Assembly.LoadFrom(Path.GetFullPath("run/OfficeDiff-4.6.5-Windows-x64.exe"));
        var timer=new Timer{Interval=25};
        timer.Tick+=async delegate{
            if(Application.OpenForms.Count==0)return;
            timer.Stop();window=Application.OpenForms[0];
            try { await Test(); }
            catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
            finally{window.Close();}
        };
        timer.Start();
        asm.EntryPoint.Invoke(null,new object[]{new string[]{Path.GetFullPath("data/base.xlsx"),Path.GetFullPath("data/mix.xlsx")}});
    }
}
