using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OfficeDiff
{
    internal sealed partial class Package
    {
        Dictionary<string,Color> palette;
        XElement formatScheme;

        void LoadTheme()
        {
            if (palette!=null) return;
            palette=new Dictionary<string,Color> {
                {"dk1",Color.Black},{"lt1",Color.White},{"dk2",Color.FromArgb(31,73,125)},
                {"lt2",Color.FromArgb(238,236,225)},{"hlink",Color.Blue},{"folHlink",Color.Purple},{"accent1",Color.FromArgb(68,114,196)},
                {"accent2",Color.FromArgb(237,125,49)},{"accent3",Color.FromArgb(165,165,165)},
                {"accent4",Color.FromArgb(255,192,0)},{"accent5",Color.FromArgb(91,155,213)},
                {"accent6",Color.FromArgb(112,173,71)}
            };
            string folder=Kind=="PowerPoint" ? "ppt" : Kind=="Word" ? "word" : "xl";
            string main=folder=="xl" ? "xl/workbook.xml" : folder=="ppt" ? "ppt/presentation.xml" : WordBody;
            var path=Links(main).Values.FirstOrDefault(p=>p.StartsWith(folder+"/theme/"))??folder+"/theme/theme1.xml";
            if (zip.GetEntry(path)==null) return;
            var root=Part(path);
            formatScheme=Find(root,"fmtScheme");
            foreach (var item in Children(root,"clrScheme"))
                palette[item.Name.LocalName]=Paint(item,Color.Black);
        }

        static int ByteValue(double v) { return (int)Math.Min(255,Math.Max(0,Math.Round(v))); }

        Color Paint(XElement holder,Color fallback)
        {
            if (holder==null) return fallback;
            var c=holder.Elements().FirstOrDefault(n=>n.Name.LocalName.EndsWith("Clr",StringComparison.Ordinal));
            if (c==null) return fallback;
            string value=Attr(c,"val")??"";
            Color color=fallback;
            switch (c.Name.LocalName)
            {
                case "srgbClr": color=Ink(value,fallback); break;
                case "sysClr": color=Ink(Attr(c,"lastClr"),fallback); break;
                case "prstClr":
                    var named=Color.FromName(value);
                    if (named.IsKnownColor) color=named;
                    break;
                case "schemeClr":
                    if (value=="tx1" || value=="tx2") value="dk"+value[2];
                    if (value=="bg1" || value=="bg2") value="lt"+value[2];
                    if (!palette.TryGetValue(value,out color)) color=fallback;
                    break;
            }
            double a=color.A,r=color.R,g=color.G,b=color.B;
            foreach (var mod in c.Elements())
            {
                double v=Number(mod,"val")/100000;
                switch (mod.Name.LocalName)
                {
                    case "alpha": a=255*v; break;
                    case "alphaMod": a*=v; break;
                    case "shade": case "lumMod": r*=v; g*=v; b*=v; break;
                    case "tint": r=255-(255-r)*v; g=255-(255-g)*v; b=255-(255-b)*v; break;
                    case "lumOff": r+=255*v; g+=255*v; b+=255*v; break;
                }
            }
            return Color.FromArgb(ByteValue(a),ByteValue(r),ByteValue(g),ByteValue(b));
        }

        // DrawingML uses names, SpreadsheetML uses positions (light first).
        static readonly string[] themeKeys={
            "lt1","dk1","lt2","dk2","accent1","accent2","accent3","accent4","accent5","accent6","hlink","folHlink"
        };
        static readonly int[] indexedRgb={
            0x000000,0xFFFFFF,0xFF0000,0x00FF00,0x0000FF,0xFFFF00,0xFF00FF,0x00FFFF,
            0x000000,0xFFFFFF,0xFF0000,0x00FF00,0x0000FF,0xFFFF00,0xFF00FF,0x00FFFF,
            0x800000,0x008000,0x000080,0x808000,0x800080,0x008080,0xC0C0C0,0x808080,
            0x9999FF,0x993366,0xFFFFCC,0xCCFFFF,0x660066,0xFF8080,0x0066CC,0xCCCCFF,
            0x000080,0xFF00FF,0xFFFF00,0x00FFFF,0x800080,0x800000,0x008080,0x0000FF,
            0x00CCFF,0xCCFFFF,0xCCFFCC,0xFFFF99,0x99CCFF,0xFF99CC,0xCC99FF,0xFFCC99,
            0x3366FF,0x33CCCC,0x99CC00,0xFFCC00,0xFF9900,0xFF6600,0x666699,0x969696,
            0x003366,0x339966,0x003300,0x333300,0x993300,0x993366,0x333399,0x333333
        };
        XElement[] customColors;

        static Color Luminance(Color c,double tint)
        {
            if (tint==0 || tint < -1 || tint>1) return c;
            double old=c.GetBrightness();
            double next=tint<0 ? old*(1+tint) : old+(1-old)*tint;
            double scale=old==0 || old==1 ? 0 : Math.Min(next,1-next)/Math.Min(old,1-old);
            double offset=255*(next-old*scale);
            return Color.FromArgb(ByteValue(offset+c.R*scale),ByteValue(offset+c.G*scale),ByteValue(offset+c.B*scale));
        }

        Color SheetInk(XElement node,Color fallback)
        {
            if (node==null) return fallback;
            Color result=Ink(Attr(node,"rgb"),fallback);
            int i;
            if (Int32.TryParse(Attr(node,"theme"),out i) && i>=0 && i<themeKeys.Length)
            {
                LoadTheme();
                result=palette[themeKeys[i]];
            }
            else if (Int32.TryParse(Attr(node,"indexed"),out i) && i>=0)
            {
                if (i<indexedRgb.Length) result=Color.FromArgb(indexedRgb[i] | unchecked((int)0xff000000));
                if (customColors!=null && i<customColors.Length) result=Ink(Attr(customColors[i],"rgb"),result);
            }
            return Luminance(result,Number(node,"tint"));
        }

        Color WordInk(XElement node,Color fallback)
        {
            string key=Attr(node,"themeColor");
            var direct=Ink(Attr(node,"val"),fallback);
            if (String.IsNullOrEmpty(key) || key=="none") return direct;
            switch (key)
            {
                case "dark1":case "text1": key="dk1";break;
                case "dark2":case "text2": key="dk2";break;
                case "light1":case "background1": key="lt1";break;
                case "light2":case "background2": key="lt2";break;
                case "hyperlink": key="hlink";break;
                case "followedHyperlink": key="folHlink";break;
            }
            LoadTheme();
            Color actual;
            if (!palette.TryGetValue(key,out actual)) return direct;
            byte scale;
            if (Byte.TryParse(Attr(node,"themeShade"),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out scale))
                return Luminance(actual,scale/255.0-1);
            if (Byte.TryParse(Attr(node,"themeTint"),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out scale))
                return Luminance(actual,1-scale/255.0);
            return actual;
        }

        Color DrawingInk(XElement node,Color fallback)
        {
            if (node==null) return fallback;
            var fill=node.Name.LocalName=="solidFill" ? node : Find(node,"solidFill")??node;
            if (Child(fill,"schemeClr")!=null) LoadTheme();
            return Paint(fill,fallback);
        }
    }
}
