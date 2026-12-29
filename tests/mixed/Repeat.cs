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
 static Type api; static string prefix="";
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
 static void Check(string a,string b,string variant){
  string id=prefix+a+"-"+b+"-"+variant;
  try{
   using(var s=(IDisposable)Activator.CreateInstance(api)){
    bool ignore=variant!="strict";
    string file=variant=="strict"?"space":variant;
    var paths=variant.StartsWith("word")?new[]{"data/"+variant.Replace("fill",variant.Contains("text")?"":"0")+".doc","data/"+variant+".doc"}:new[]{"data/base."+a,"data/"+file+"."+b};
    int pages=(int)Call(s,"Start",paths,none);
    var direct=new List<string>();var bg=new List<string>();
    var marked=new List<int>();var search=new List<int>();
    for(int n=1;n<=pages;n++){
     using(var pair=(IDisposable)Call(s,"Read",n,ignore,none,true)){
      var visible=((IEnumerable)Call(s,"Entries",n,pair)).Cast<object>().Select(Entry).ToList();
      if(visible.Count>0)marked.Add(n);
      direct.AddRange(visible);
      if((bool)Get(pair,"Changed")!=(visible.Count>0))throw new Exception("marks != entries on "+n);
      if(false){
       foreach(string side in new[]{"Left","Right"}){
        var frame=Get(pair,side);
        if(frame!=null)((Bitmap)Get(frame,"Page")).Save("shots/"+a+"-"+n+"-"+side+".png",ImageFormat.Png);
       }
      }
     }
     var indexed=((IEnumerable)Call(s,"ScanEntries",n,ignore,none)).Cast<object>().Select(Entry);
     bg.AddRange(indexed);
    }
    if(Get(s,"Sheets")!=null){
     int p=0;
     for(;;){
      int next=(int)Call(s,"FindSheet",p,1,ignore,true,none,null);
      if(next==0)break;
      if(next<=p || next>pages) throw new Exception("wrong search position");
      search.Add(next);p=next;
     }
    }else search=marked;
    string state=(!bg.SequenceEqual(direct) || !search.SequenceEqual(marked))?"MISMATCH":"OK";
    File.WriteAllLines("run/"+id+".tsv",direct.ToArray(),new UTF8Encoding(false));
    File.WriteAllLines("run/"+id+"-bg.tsv",bg.ToArray(),new UTF8Encoding(false));
    Console.WriteLine(id+"\t"+state+"\t"+pages+"\t"+direct.Count+"\t"+String.Join(",",marked)+"\t"+bg.Count+"\t"+String.Join(",",search));
   }
  }catch(Exception ex){Console.WriteLine(id+"\tERROR\t"+Safe(ex.GetBaseException().Message));Console.Error.WriteLine(id+"\n"+ex);}
 }
 static void Main(string[] args){
  var assembly=Assembly.LoadFrom(Path.GetFullPath("run/OfficeDiff-4.6.5-Windows-x64.exe"));
  assembly.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
  api=assembly.GetType("OfficeDiff.RenderSession");
  Check("doc","doc","wordfill");
  Check("doc","doc","wordtextfill");
  for(int i=2;i<=3;i++){
   prefix="r"+i+"-";
   foreach(string ext in new[]{"ppt","pptx","vsd","vsdx"})
    foreach(string variant in new[]{"base","fill","move","line","mix"})Check(ext,ext,variant);
   foreach(string variant in new[]{"base","space"}){Check("vsd","vsdx",variant);Check("vsdx","vsd",variant);}
  }
 }
}
