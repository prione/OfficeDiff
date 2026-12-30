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

 static string Box(Bitmap a,Bitmap b)
 {
  var area=new Rectangle(0,0,a.Width,a.Height);
  var l=a.LockBits(area,ImageLockMode.ReadOnly,a.PixelFormat);
  var r=b.LockBits(area,ImageLockMode.ReadOnly,b.PixelFormat);
  try{
   int x0=a.Width,y0=a.Height,x1=-1,y1=-1,n=0;
   var first=new int[a.Width];var second=new int[a.Width];
   for(int y=0;y<a.Height;y++){
    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(l.Scan0,y*l.Stride),first,0,first.Length);
    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(r.Scan0,y*r.Stride),second,0,second.Length);
    for(int x=0;x<first.Length;x++) if(((first[x]^second[x])&0xffffff)!=0){
     x0=Math.Min(x0,x);x1=Math.Max(x1,x);y0=Math.Min(y0,y);y1=Math.Max(y1,y);n++;
    }
   }
   return n==0?"0":String.Join(" ",new[]{n,x0,y0,x1,y1});
  }finally{a.UnlockBits(l);b.UnlockBits(r);}
 }
 static void Check(string ext,string variant){
   using(var s=(IDisposable)Activator.CreateInstance(api)){
    var paths=new[]{"data/base."+ext,"data/"+variant+"."+ext};
    Call(s,"Start",paths,none);
    for(int round=1;round<=2;round++)
    using(var pair=(IDisposable)Call(s,"Read",1,true,none,true)){
     var l=Get(pair,"Left");var r=Get(pair,"Right");
     var visible=((IEnumerable)Call(s,"Entries",1,pair)).Cast<object>().ToArray();
     var line=ext+"\t"+variant+"\t"+round+"\t"+visible.Length;
     foreach(var surface in new[]{"Page","GraphicsLayer"})
       line+="\t"+Box((Bitmap)Get(l,surface),(Bitmap)Get(r,surface));
     var page=(Bitmap)Get(l,"Page");
     Console.WriteLine(line+"\t"+page.Width+"\t"+page.Height);
    }
   }
 }
 static void Main(string[] args){
  var assembly=Assembly.LoadFrom(Path.GetFullPath("run/OfficeDiff-4.6.7-Windows-x64.exe"));
  assembly.GetType("OfficeDiff.Program").GetMethod("InstallReader",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
  api=assembly.GetType("OfficeDiff.RenderSession");

  foreach(string ext in args)
    foreach(string v in new[]{"base","fill","move","line","body","label","color"}) Check(ext,v);
 }
}
