using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Globalization;

class Toggle {
    static Form window;
    static Control view;
    static Button button;
    static string[] opt;
    static readonly BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
    static object Get(string k,object obj=null) {
        obj=obj??window;
        var f=obj.GetType().GetField(k,flags);
        return f!=null ? f.GetValue(obj) : obj.GetType().GetProperty(k,flags).GetValue(obj,null);
    }
    static void Call(string m,params object[] xs) {window.GetType().GetMethod(m,flags).Invoke(window,xs);}
    static double Ms(Stopwatch t){ return Math.Round(t.Elapsed.TotalMilliseconds,2); }
    static void Require(bool b,string reason){if(!b) throw new Exception(reason);}
    static async Task Wait(Stopwatch t,bool search) {
        while ((bool)Get("busy") || (search && Get("indexJob")!=null) || Get("reading",view)!=null ||
               (search && Get("scan")!=null)) {
            if(t.Elapsed.TotalSeconds>300)throw new TimeoutException();
            await Task.Delay(5);
        }
        Require(!(bool)Get("scanFailed") && Get("Pair",view)!=null,"scan or open failed");
        if(search) Require((int)Get("through")==(int)Get("pages"),"scan incomplete");
        view.Update();button.Update();
        if(search)((Control)Get("list")).Update();
    }
    static int Count(){return (int)Get("Total",Get("Rows",Get("list")));}
    static async Task Trial(string key,string[] paths,int loose,int exact,int repetitions,bool first){
        if(!first) {Call("Home");Call("AcceptFiles",paths,-1);}
        var t=Stopwatch.StartNew();
        while ((bool)Get("busy") || Get("Pair",view)==null) {
            if(t.Elapsed.TotalSeconds>300)throw new TimeoutException();
            await Task.Delay(5);
        }
        view.Update();
        Require((bool)Get("Active",button),"default");
        var page=Get("current");var pos=Get("ScrollOffset",view);var zoom=Get("Zoom",view);
        Console.WriteLine("# "+key+" pages="+Get("pages")+" initial="+Count()+" client="+window.ClientSize);
        for(int i=1;i<=repetitions*2;i++){
            bool ignore=i%2==0;
            await Task.Delay(100);
            var before=Get("Pair",view);
            Console.WriteLine("# before click index="+(Get("indexJob")!=null)+" scan="+(Get("scan")!=null)+" enabled="+button.Enabled+" busy="+Get("busy"));
            t.Restart();
            button.PerformClick();
            var click=Ms(t);
            await Wait(t,false);
            var screen=Ms(t);
            Require((bool)Get("Changed",Get("Pair",view))==!ignore,"first visible A1 mark differs from mode");
            Console.WriteLine("# A1 changed="+Get("Changed",Get("Pair",view))+" index still running="+(Get("indexJob")!=null));
            Require(!Object.ReferenceEquals(Get("Pair",view),before) && (bool)Get("Active",button)==ignore,"toggle");
            Require(Object.Equals(Get("current"),page) && Object.Equals(Get("ScrollOffset",view),pos) && Object.Equals(Get("Zoom",view),zoom),"position");
            await Wait(t,true);
            var all=Ms(t);
            int count=Count(), want=ignore ? loose : exact;
            Console.WriteLine(String.Join("\t",new object[]{key,i,ignore?"ON":"OFF",click,screen,all,count,want,Process.GetCurrentProcess().PeakWorkingSet64/1024}));
            Require(count==want,key+" "+i+" wrong count "+count+" expected "+want);
        }
    }
    static async Task Run(){
        view=(Control)Get("spread");button=(Button)Get("spaces");
        Console.WriteLine("case\tstep\tignore\treturn_ms\tview_ms\tall_ms\tdiffs\texpected\tpeakKiB");
        int index=0;
        foreach(var row in File.ReadAllLines(opt[1])){
            var a=row.Split('\t');
            await Trial(a[0],new[]{Path.GetFullPath(a[1]),Path.GetFullPath(a[2])},Int32.Parse(a[3]),Int32.Parse(a[4]),Int32.Parse(a[5]),index++==0);
        }
        Console.WriteLine("# PASS");
    }
    [STAThread] static void Main(string[] args){
        opt=args;
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture;
        var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var t=new Timer{Interval=25};
        t.Tick+=async delegate{
            if(Application.OpenForms.Count==0)return;
            t.Stop();window=Application.OpenForms[0];
            try { await Run(); }
            catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
            finally{window.Close();}
        };
        t.Start();
        var inputs=File.ReadLines(args[1]).First().Split('\t');
        asm.EntryPoint.Invoke(null,new object[]{new[]{Path.GetFullPath(inputs[1]),Path.GetFullPath(inputs[2])}});
    }
}
