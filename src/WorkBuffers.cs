using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OfficeDiff
{
    // The UI gives a surface back only after the old pair has been detached.
    // A package owns at most two idle surfaces, including the comparison layer.
    sealed class SurfacePool : IDisposable
    {
        readonly List<Bitmap> idle=new List<Bitmap>();
        bool closed;

        public Bitmap Rent(int w,int h)
        {
            lock (idle)
            {
                for (int i=idle.Count-1;i>=0;i--)
                {
                    var b=idle[i];
                    if (b.Width!=w || b.Height!=h) continue;
                    idle.RemoveAt(i);
                    return b;
                }
            }
            return new Bitmap(w,h,PixelFormat.Format32bppRgb);
        }

        public void Return(Bitmap b)
        {
            lock (idle)
            {
                if (closed || b.Width*b.Height>1000000) { b.Dispose();return; }
                if (idle.Count==2) { idle[0].Dispose();idle.RemoveAt(0); }
                idle.Add(b);
            }
        }

        public void Dispose()
        {
            lock (idle)
            {
                closed=true;
                foreach (var b in idle) b.Dispose();
                idle.Clear();
            }
        }
    }

    // Bounded native operations on pinned, blittable buffers. No hash shortcuts:
    // differing encodings still go to the existing pixel comparison.
    static class ByteBlocks
    {
        static readonly bool Windows=Environment.OSVersion.Platform==PlatformID.Win32NT;
        [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl,EntryPoint="memcmp")]
        static extern int CompareWindows([In] byte[] a,[In] byte[] b,UIntPtr n);
        [DllImport("libc",CallingConvention=CallingConvention.Cdecl,EntryPoint="memcmp")]
        static extern int CompareUnix([In] byte[] a,[In] byte[] b,UIntPtr n);
        [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl,EntryPoint="memchr")]
        static extern IntPtr FindWindows([In] byte[] a,int c,UIntPtr n);
        [DllImport("libc",CallingConvention=CallingConvention.Cdecl,EntryPoint="memchr")]
        static extern IntPtr FindUnix([In] byte[] a,int c,UIntPtr n);

        public static bool Same(byte[] a,byte[] b,int size)
        {
            if (size==0) return true;
            if (size<0 || size>a.Length || size>b.Length) throw new ArgumentOutOfRangeException("size");
            var n=(UIntPtr)(uint)size;
            return (Windows ? CompareWindows(a,b,n) : CompareUnix(a,b,n))==0;
        }

        [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl,EntryPoint="memchr")]
        static extern IntPtr SearchWindows(IntPtr a,int c,UIntPtr n);
        [DllImport("libc",CallingConvention=CallingConvention.Cdecl,EntryPoint="memchr")]
        static extern IntPtr SearchUnix(IntPtr a,int c,UIntPtr n);

        public static int IndexOf(IntPtr start,byte value,int length)
        {
            if (length<=0) return -1;
            var n=(UIntPtr)(uint)length;
            var at=Windows ? SearchWindows(start,value,n) : SearchUnix(start,value,n);
            return at==IntPtr.Zero ? -1 : (int)(at.ToInt64()-start.ToInt64());
        }

        public static bool Contains(byte[] a,byte value,int size)
        {
            if (size==0) return false;
            if (size<0 || size>a.Length) throw new ArgumentOutOfRangeException("size");
            var n=(UIntPtr)(uint)size;
            return (Windows ? FindWindows(a,value,n) : FindUnix(a,value,n))!=IntPtr.Zero;
        }
    }
}
