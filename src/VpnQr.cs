using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretDesktop
{
    // Decode on the user's device. A QR result follows exactly the same validation
    // and confirmation path as pasted text. Never visit a URL during decoding.
    internal static class VpnQr
    {
        internal static readonly Lazy<Assembly> Library=new Lazy<Assembly>(()=>{
            using (var stream=typeof(VpnQr).Assembly.GetManifestResourceStream("Vpn.zxing.dll"))
            using (var data=new MemoryStream()) { stream.CopyTo(data); return Assembly.Load(data.ToArray()); }
        });

        internal static bool IsImage(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant()) {
                case ".jpg": case ".jpeg": case ".png": case ".bmp": return true;
                default: return false;
            }
        }

        internal static string ReadFile(string path)
        {
            using (var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if (input.Length>8*1024*1024) throw new InvalidDataException("Выбери изображение с QR-кодом до 8 МБ.");
                const BitmapCreateOptions options=BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile;
                const BitmapCacheOption cache=BitmapCacheOption.OnDemand;
                BitmapDecoder decoder;
                switch (Path.GetExtension(path).ToLowerInvariant()) {
                    case ".jpeg": case ".jpg": decoder=new JpegBitmapDecoder(input,options,cache); break;
                    case ".png": decoder=new PngBitmapDecoder(input,options,cache); break;
                    case ".bmp": decoder=new BmpBitmapDecoder(input,options,cache); break;
                    default: throw new InvalidDataException("Нужен QR-код в формате PNG, JPG или BMP.");
                }
                return Decode(decoder.Frames[0]);
            }
        }

        internal static string Decode(BitmapSource bitmap)
        {
            int w=bitmap.PixelWidth, h=bitmap.PixelHeight;
            if (w<21 || h<21 || w>8192 || h>8192 || (long)w*h>16777216)
                throw new InvalidDataException("Обрежь изображение вокруг QR-кода и попробуй снова.");
            if (Math.Max(w,h)>1600) {
                double scale=1600.0/Math.Max(w,h);
                bitmap=new TransformedBitmap(bitmap,new ScaleTransform(scale,scale));
                w=bitmap.PixelWidth; h=bitmap.PixelHeight;
            }
            if (bitmap.Format!=PixelFormats.Bgra32) bitmap=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
            byte[] pixels=new byte[w*h*4];
            try {
                bitmap.CopyPixels(pixels,w*4,0);
                // Normalise transparent areas to white, as in a printed code.
                for (int i=0;i<pixels.Length;i+=4) {
                    int alpha=pixels[i+3];
                    if (alpha==255) continue;
                    for (int ch=0;ch<3;ch++) pixels[i+ch]=(byte)(255-alpha+pixels[i+ch]*alpha/255);
                    pixels[i+3]=255;
                }
                var lib=Library.Value;
                var type=lib.GetType("ZXing.BarcodeFormat",true);
                var formats=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));
                formats.Add(Enum.Parse(type,"QR_CODE"));
                dynamic reader=Activator.CreateInstance(lib.GetType("ZXing.BarcodeReaderGeneric",true));
                reader.Options.PossibleFormats=(dynamic)formats;
                reader.Options.TryHarder=true;
                reader.Options.TryInverted=true;
                reader.AutoRotate=true;
                dynamic format=Enum.Parse(lib.GetType("ZXing.RGBLuminanceSource+BitmapFormat",true),"BGRA32");
                dynamic result=reader.Decode(pixels,w,h,format);
                string text=result==null ? null : (string)result.Text;
                if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException("QR-код не найден. Выбери чёткое изображение с одним кодом.");
                return VpnImport.Unwrap(text);
            } finally { Array.Clear(pixels,0,pixels.Length); }
        }
    }
}
