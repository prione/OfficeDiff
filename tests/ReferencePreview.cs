using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace OfficeDiff
{
    internal static class Preview
    {
        // Decode only the selected pair. A copy lets us close the input and the ZIP immediately.
        public static Bitmap Load(string path, Item image)
        {
            if (image == null) return null;
            using (var data = new MemoryStream(Package.ImageBytes(path, image)))
            using (var source = Image.FromStream(data, false, false))
            {
                if ((long)source.Width * source.Height > 32000000)
                    throw new InvalidDataException("プレビューの上限は 3,200 万画素です。");
                var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(copy))
                    g.DrawImage(source, new Rectangle(Point.Empty, copy.Size));
                return copy;
            }
        }

        // Display unchanged pixels faintly; saturate differences in magenta.
        public static Bitmap Mask(Bitmap before, Bitmap after, out long changed)
        {
            int w = Math.Max(before.Width, after.Width), h = Math.Max(before.Height, after.Height);
            if ((long)w * h > 32000000) throw new InvalidDataException("画像が大きすぎるため強調表示できません。");
            var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            changed = 0;
            try
            {
                var left = Lock(before, ImageLockMode.ReadOnly);
                try
                {
                    var right = Lock(after, ImageLockMode.ReadOnly);
                    try
                    {
                        var dest = Lock(result, ImageLockMode.WriteOnly);
                        try
                        {
                            int[] a = new int[w], b = new int[w], row = new int[w];
                            for (int y = 0; y < h; y++)
                            {
                                if (y < left.Height) Marshal.Copy(IntPtr.Add(left.Scan0, y * left.Stride), a, 0, left.Width);
                                if (y < right.Height) Marshal.Copy(IntPtr.Add(right.Scan0, y * right.Stride), b, 0, right.Width);
                                for (int x = 0; x < w; x++)
                                {
                                    bool l = x < left.Width && y < left.Height;
                                    bool r = x < right.Width && y < right.Height;
                                    if (l != r || (l && a[x] != b[x]))
                                    {
                                        row[x] = unchecked((int)0xffe51364);
                                        changed++;
                                    }
                                    else row[x] = l ? (a[x] & 0xffffff) | (int)((uint)a[x] >> 26 << 24) : 0;
                                }
                                Marshal.Copy(row, 0, IntPtr.Add(dest.Scan0, y * dest.Stride), w);
                            }
                        }
                        finally { result.UnlockBits(dest); }
                    }
                    finally { after.UnlockBits(right); }
                }
                finally { before.UnlockBits(left); }
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        static BitmapData Lock(Bitmap bitmap, ImageLockMode mode)
        {
            return bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), mode, PixelFormat.Format32bppArgb);
        }

        // Return changed character ranges for a selected text pair. Bound the cost
        // for very long paragraphs by falling back to a prefix/suffix comparison.
        public static bool[][] Highlights(string left, string right, bool ignore)
        {
            var flags = new[] { new bool[left.Length], new bool[right.Length] };
            var a = Positions(left, ignore);
            var b = Positions(right, ignore);
            int m = a.Count, n = b.Count, i = 0;
            while (i < m && i < n && left[a[i]] == right[b[i]]) i++;
            while (m > i && n > i && left[a[m - 1]] == right[b[n - 1]]) { m--; n--; }
            int j = i;
            if (m > i && n > i && (long)(m - i) * (n - i) <= 250000)
            {
                int start = i;
                var lcs = new int[m-start+1, n-start+1];
                for (int x = m-1; x >= start; x--)
                    for (int y = n-1; y >= start; y--)
                        lcs[x-start, y-start] = left[a[x]] == right[b[y]]
                            ? 1 + lcs[x-start+1, y-start+1]
                            : Math.Max(lcs[x-start+1, y-start], lcs[x-start, y-start+1]);
                while (i < m && j < n)
                {
                    if (left[a[i]] == right[b[j]]) { i++; j++; }
                    else if (lcs[i-start+1, j-start] >= lcs[i-start, j-start+1]) flags[0][a[i++]] = true;
                    else flags[1][b[j++]] = true;
                }
            }
            while (i < m) flags[0][a[i++]] = true;
            while (j < n) flags[1][b[j++]] = true;
            return flags;
        }

        static List<int> Positions(string text, bool ignore)
        {
            var positions = new List<int>(text.Length);
            for (int i = 0; i < text.Length; i++)
                if (!ignore || !(Char.IsWhiteSpace(text[i]) || text[i] == '\u200b')) positions.Add(i);
            return positions;
        }
    }
}
