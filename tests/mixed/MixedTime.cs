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
class Matrix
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
 static void Main(string[] args){
  var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
  assembly.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
  api=assembly.GetType("OfficeDiff.RenderSession");
  string version=assembly.GetName().Version.ToString(3);
  for(int round=0;round<=3;round++){
   foreach(var ext in new[]{"doc","docx","ppt","pptx","xls","xlsx","vsd","vsdx"}){
    if(ext=="doc" && version=="4.3") continue;
    var paths=new[]{"data/base."+ext,"data/mix."+ext};
    using(var s=(IDisposable)Activator.CreateInstance(api)){
     var t=System.Diagnostics.Stopwatch.StartNew();
     int pages=(int)Call(s,"Start",paths,none);
     long first=0;int changes=0;
     using(var pair=(IDisposable)Call(s,"Read",1,true,none,true)){
      first=t.ElapsedMilliseconds;
      changes=((IEnumerable)Call(s,"Entries",1,pair)).Cast<object>().Count();
     }
     for(int n=1;n<=pages;n++) ((IEnumerable)Call(s,"ScanEntries",n,true,none)).Cast<object>().Count();
     t.Stop();
     if(version=="4.6.5" && changes!=6)throw new Exception("marks "+ext);
     Console.WriteLine(String.Join(",",new object[]{version,round,ext,first,t.ElapsedMilliseconds,changes}));
    }
   }
  }
 }
}
