using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
class VerifySpaces
{
 const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
 static Type api;
 static CancellationToken none=CancellationToken.None;
 static object Get(object o,string key){
  var field=o.GetType().GetField(key,flags);
  if (field!=null)return field.GetValue(o);
  return o.GetType().GetProperty(key,flags).GetValue(o,null);
 }
 static object Call(object o,string key,params object[] args){
  object value=o.GetType().GetMethod(key,flags).Invoke(o,args);
  var task=value as Task;
  if(task==null)return value;
  task.GetAwaiter().GetResult();
  return Get(value,"Result");
 }
 static string Safe(object t){return t.ToString().Replace('\t',' ').Replace('\n',' ').Replace('\r',' ');}
 static string Entry(object row){
  var rect=(RectangleF)Get(row,"Area");
  return String.Join("\t",new object[]{Get(row,"Page"),Get(row,"Type"),Safe(Get(row,"Location")),Safe(Get(row,"Detail")),rect.X,rect.Y,rect.Width,rect.Height,Get(row,"Left"),Get(row,"Right")});
 }
 static List<string> Check(object s,int pages,bool ignore){
    var marked=new List<int>();var listed=new List<int>();var output=new List<string>();
    if(Get(s,"Sheets")!=null){
        for(int n=0;;){
            int next=(int)Call(s,"FindSheet",n,1,ignore,true,none,null);
            if(next==0)break;
            if(next<=n || next>pages)throw new Exception("invalid search page");
            listed.Add(next);
            n=next;
        }
    }
    for(int n=1;n<=pages;n++){
        var scan=((IEnumerable)Call(s,"ScanEntries",n,ignore,none)).Cast<object>().Select(Entry).ToList();
        using(var pair=(IDisposable)Call(s,"Read",n,ignore,none,true)){
            var direct=((IEnumerable)Call(s,"Entries",n,pair)).Cast<object>().Select(Entry).ToList();
            if(!direct.SequenceEqual(scan) || (bool)Get(pair,"Changed")!=(direct.Count>0))
                throw new Exception("scan/display mismatch: "+n);
            if(direct.Count!=0)marked.Add(n);
            output.AddRange(direct);
        }
    }
    if(Get(s,"Sheets")!=null && !listed.SequenceEqual(marked)) throw new Exception("search mismatch");
    return output;
 }
 static void Main(string[] args) {
    var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
    assembly.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
    api=assembly.GetType("OfficeDiff.RenderSession");
    int misses=0;
    var details=new StreamWriter(args[2],false,new UTF8Encoding(false));
    Console.WriteLine("case\tmode\texpected\tactual\tresult");
    foreach(var input in File.ReadAllLines(args[1]).Reverse()){
        var r=input.Split('\t');
        using(var s=(IDisposable)Activator.CreateInstance(api)){
            int pages=(int)Call(s,"Start",new string[]{r[1],r[2]},none);
            foreach(bool ignore in new[]{true,false}){
                var rows=Check(s,pages,ignore);
                int want=Int32.Parse(r[ignore?3:4]);
                string mode=ignore?"ON":"OFF";
                if(want!=rows.Count)misses++;
                Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",r[0],mode,want,rows.Count,want==rows.Count?"OK":"FAIL");
                foreach(string row in rows)details.WriteLine(r[0]+"\t"+mode+"\t"+row);
                details.Flush();
            }
        }
    }
    details.Close();Console.WriteLine("# failures="+misses);
    if(misses>0)Environment.ExitCode=1;
 }
}
