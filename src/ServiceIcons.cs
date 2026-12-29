using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretDesktop
{
    // Only the bundled, versioned catalog is used. Searching for an application
    // or a private domain never results in a network request for an icon.
    internal sealed class ServiceIcon
    {
        static readonly Lazy<Dictionary<string,ServiceIcon>> entries=
            new Lazy<Dictionary<string,ServiceIcon>>(Catalog);
        readonly Lazy<BitmapSource> source;
        internal readonly bool LightBackground;
        internal BitmapSource Image { get { return source.Value; } }

        ServiceIcon(byte[] data,bool light)
        {
            LightBackground=light;
            source=new Lazy<BitmapSource>(()=>{
                using (var stream=new MemoryStream(data,false)) {
                    var icon=new BitmapImage();
                    icon.BeginInit();
                    icon.CacheOption=BitmapCacheOption.OnLoad;
                    icon.StreamSource=stream;
                    icon.EndInit();
                    icon.Freeze();
                    return icon;
                }
            });
        }
        static Dictionary<string,ServiceIcon> Catalog()
        {
            var icons=new Dictionary<string,ServiceIcon>(StringComparer.OrdinalIgnoreCase);
            using (var stream=typeof(ServiceIcon).Assembly.GetManifestResourceStream("Routes.services.zip"))
            using (var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
                string index;
                using (var reader=new StreamReader(zip.GetEntry("index.tsv").Open())) index=reader.ReadToEnd();
                foreach (string line in index.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries)) {
                    var parts=line.Split('\t');
                    using (var entry=zip.GetEntry(parts[1]).Open())
                    using (var bytes=new MemoryStream()) {
                        entry.CopyTo(bytes);
                        icons.Add(parts[0],new ServiceIcon(bytes.ToArray(),parts[2]=="1"));
                    }
                }
            }
            return icons;
        }
        internal static ServiceIcon Find(string name)
        {
            ServiceIcon icon;
            return name!=null && entries.Value.TryGetValue(name,out icon) ? icon : null;
        }
    }

    public sealed partial class Shell
    {
        static Image RouteImage(ImageSource bitmap)
        {
            var image=new Image { Source=bitmap,Stretch=Stretch.Uniform,SnapsToDevicePixels=true };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            return image;
        }
        FrameworkElement ServiceBadge(string title)
        {
            var icon=ServiceIcon.Find(title);
            if (icon==null) return IconShape(WebGlyph,26,Muted);
            return new Border { Width=28,Height=28,CornerRadius=new CornerRadius(7),
                Background=icon.LightBackground ? Color("#EFF3F2") : Brushes.Transparent,
                Padding=new Thickness(icon.LightBackground ? 3 : 1),Child=RouteImage(icon.Image) };
        }
    }
}
