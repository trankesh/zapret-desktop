using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows;

namespace ZapretDesktop
{
    internal static class AccentTheme
    {
        public const string Default = "#A5DBCB";
        public static string Normalize(string value)
        {
            if (value == null) return null;
            value = value.Trim(); if (value.StartsWith("#")) value = value.Substring(1);
            return Regex.IsMatch(value, "^[0-9a-fA-F]{6}$") ? "#" + value.ToUpperInvariant() : null;
        }
        static Color Parse(string value) { return (Color)ColorConverter.ConvertFromString(value); }
        static string Blend(string hex, Color other, double amount)
        {
            var c = Parse(hex);
            return String.Format("#{0:X2}{1:X2}{2:X2}", (byte)Math.Round(c.R * (1 - amount) + other.R * amount), (byte)Math.Round(c.G * (1 - amount) + other.G * amount), (byte)Math.Round(c.B * (1 - amount) + other.B * amount));
        }
        static double Channel(byte value) { double v = value / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        static double Luminance(string hex) { var c = Parse(hex); return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B); }
        static double Contrast(string foreground,string background)
        {
            double a=Luminance(foreground), b=Luminance(background);
            return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
        }
        public static string TextColor(string hex) { return Contrast("#111114",hex)>=4.5 ? "#111114" : "#FFFFFF"; }
        static string ReadableOn(string hex,string surface)
        {
            for (int step=0;step<20;step++) {
                string candidate=Blend(hex,Colors.White,step/20.0);
                if (Contrast(candidate,surface)>=4.6) return candidate;
            }
            return "#FFFFFF";
        }
        public static string Readable(string hex) { return ReadableOn(hex,Neutral(hex,41,.11)); }
        // Keep surface luminance stable when a light or very dark custom seed is used.
        static string Neutral(string hex,int tone,double chroma)
        {
            var c=Parse(hex);
            double center=(c.R+c.G+c.B)/3.0;
            Func<byte,byte> channel=x=>(byte)Math.Max(0,Math.Min(255,Math.Round(tone+(x-center)*chroma)));
            return String.Format("#{0:X2}{1:X2}{2:X2}",channel(c.R),channel(c.G),channel(c.B));
        }
        public static string Markup(string source, string hex)
        {
            hex = Normalize(hex) ?? Default;
            string visible=Readable(hex), tint=Blend(visible,Parse(Neutral(hex,22,.08)),.79);
            string light=ReadableOn(Blend(visible,Colors.White,.25),tint);
            string fill=Contrast(hex,Neutral(hex,28,.08))<3.0 ? visible : hex;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "#FFAD58", visible }, { "#FFB667", light }, { "#FFB46C", light }, { "#FFBD78", light }, { "#FFC078", light },
                { "#2A190B", TextColor(visible) }, { "#53351C", tint }, { "#443327", tint }, { "#46372C", tint }, { "#FFD1A0", light }, { "#3E7158", tint }, { "#211A15", tint },
                { "#111514",Neutral(hex,17,.065) }, { "#1C2220",Neutral(hex,30,.09) }, { "#262D29",Neutral(hex,42,.11) },
                { "#48534E",Neutral(hex,77,.14) }, { "#171D1A",Neutral(hex,24,.08) }, { "#252F2A",Neutral(hex,38,.10) },
                { "#B9C6BF",Neutral(hex,195,.15) }, { "#53615A",Neutral(hex,104,.14) }, { "#66756D",Neutral(hex,125,.17) }
            };
            if (!SystemParameters.ClientAreaAnimation)
                source=source.Replace("0:0:0.23","0:0:0").Replace("PopupAnimation=\"Fade\"","PopupAnimation=\"None\"");
            source = Regex.Replace(source, String.Join("|", values.Keys.Select(Regex.Escape)), m => values[m.Value], RegexOptions.IgnoreCase);
            return source.Replace("<Window.Resources>", "<Window.Resources><SolidColorBrush x:Key=\"AccentBrush\" Color=\"" + visible +
                "\"/><SolidColorBrush x:Key=\"AccentTextBrush\" Color=\"" + light +
                "\"/><SolidColorBrush x:Key=\"AccentFillBrush\" Color=\"" + fill +
                "\"/><SolidColorBrush x:Key=\"OnAccentBrush\" Color=\"" + TextColor(fill) +
                "\"/><SolidColorBrush x:Key=\"TonalBrush\" Color=\"" + tint +
                "\"/><SolidColorBrush x:Key=\"OnTonalBrush\" Color=\"" + light + "\"/>");
        }
    }
}
