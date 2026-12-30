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

    static int round;

    static object Get(string key,object instance=null)
    {
        var o=instance??window;
        var f=o.GetType().GetField(key,Flags);
        return f==null ? o.GetType().GetProperty(key,Flags).GetValue(o,null) : f.GetValue(o);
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

    static string working,baseline,edited;
    static int Changes(){
        object rows=Get("Rows",Get("list"));
        return (int)rows.GetType().GetProperty("Count").GetValue(rows,null);
    }
    static async Task Test()
    {
        await Wait(Stopwatch.StartNew(),true);
        Verify(Changes()==0 && Get("saveTimer")==null,"initial state");
        var controls=(Control[])Get("edit");
        Verify(controls[0].Enabled==(!svn || round>1) && controls[1].Enabled, "local / SVN access");
        int calls=0;string target="";
        window.GetType().GetField("launchOffice",Flags).SetValue(window,(Action<string>)(filename=>{calls++;target=filename;}));
        Call("SetZoom",(bool)Get("IsSheet",Get("spread")) ? 12 : 5);
        var view=Get("spread");
        view.GetType().GetMethod("ScrollToPosition",Flags).Invoke(view,new object[]{new Point(34,41),true});
        ((Control)view).Refresh();
        var expected=(Point)Get("ScrollOffset",view);
        Verify(expected==new Point(34,41),"both offsets changed");
        int page=(int)Get("current");
        var original=Get("session");
        ((Button)controls[1]).PerformClick();
        Verify(calls==1 && working==target,"select working copy");
        File.Replace(edited,working,null);
        for(int i=0;Object.ReferenceEquals(original,Get("session"));i++){
            if(i>500)throw new Exception("reload timeout");
            await Task.Delay(45);
        }
        await Wait(Stopwatch.StartNew(),true);
        ((Control)view).Refresh();
        Verify(calls==1 && Changes()==1,"refresh count "+Changes());
        Verify((float)Get("Zoom",view)==3 && (int)Get("current")==page && expected==(Point)Get("ScrollOffset",view),"zoom/page/scroll");
        Verify((int)Get("through")== (int)Get("pages") && !(bool)Get("scanFailed"),"scan incomplete");
        Call("Home");
        Verify(Get("saveTimer")==null && Get("session")==null && Get("scan")==null && Changes()==0,"uncleared state");
        await Task.Delay(130);
        var process=Process.GetCurrentProcess();
        var fds=Directory.Exists("/proc/self/fd") ? Directory.GetFiles("/proc/self/fd").Length : process.HandleCount;
        Console.WriteLine("PASS,{0},{1},{2},{3},{4},{5}",mode,round,Path.GetExtension(working),process.WorkingSet64/1024,process.Threads.Count,fds);
    }
    static bool svn;
    static string mode,folder;
    static string[] Prepare(string ext)
    {
        baseline=Path.GetFullPath("data/base."+ext);
        working=Path.Combine(folder,"作業 コピー."+ext);
        edited=Path.Combine(folder,"保存中."+ext);
        File.Copy(baseline,working,true);
        File.Copy("data/body."+ext,edited,true);
        return new string[]{baseline,working};
    }
    static async Task Cycles()
    {
        Verify(!File.Exists(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"OfficeDiff.Legacy.dll")),"test needs isolated EXE");
        round=1;
        await Test();
        string[] types={"xlsx","docx","pptx","vsdx","xls","doc","ppt","vsd"};
        for(round=2;round<=24;round++)
        {
            var pair=Prepare(types[(round-1)%types.Length]);
            Call("AcceptFiles",pair,-1);
            await Test();
        }
        await Task.Delay(1800);
        Verify(Get("request")==null && Get("saveTimer")==null && Get("session")==null && Get("scan")==null &&
               Get("filterJob")==null && Get("lookAhead")==null && Get("indexJob")==null,"job left behind");
        Console.WriteLine("PASS idle after 24 cycles");
    }
    [STAThread]static void Main(string[] argv)
    {
        mode=argv[0];
        svn=mode=="svn";
        folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))).FullName;
        var pair=Prepare("xlsx");
        var asm=Assembly.LoadFrom(Path.GetFullPath("run/OfficeDiff-4.6.7-Windows-x64.exe"));
        var timer=new Timer{Interval=25};
        timer.Tick+=async delegate{
            if(Application.OpenForms.Count==0)return;
            timer.Stop();window=Application.OpenForms[0];
            try { await Cycles(); }
            catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
            finally{window.Close();}
        };
        timer.Start();
        try { asm.EntryPoint.Invoke(null,new object[]{svn ? new[]{baseline,working,"-- BASE","作業 コピー"} : pair}); }
        finally { Directory.Delete(folder,true); }
    }
}