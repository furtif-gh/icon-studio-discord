using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IconStudio.Core;
using IconStudio.Core.Imaging;

namespace IconStudio.App.Services;

/// <summary>
/// Lecture des images avec les décodeurs intégrés à Windows (WIC) : PNG, JPEG, BMP, GIF, TIFF, ICO,
/// et WebP/HEIC/AVIF si les extensions Windows correspondantes sont installées. Aucune bibliothèque ajoutée.
/// </summary>
public static class ImageLoader
{
    /// <summary>Côté maximal de l'image de travail : largement suffisant pour une icône de 512 px,
    /// et cela évite de charger 200 Mo en mémoire pour une photo de 50 mégapixels.</summary>
    public const int MaxWorkingSide = 1600;
    private const long MaxFileBytes = 150L * 1024 * 1024;

    public static readonly string[] Extensions =
        [".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif"];

    public static bool IsSupported(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    public static RgbaImage LoadFile(string path)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) throw new IconStudioException("Le fichier est introuvable.");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new IconStudioException("Le chemin du fichier est invalide.", ex);
        }
        if (info.Length == 0) throw new IconStudioException("Le fichier est vide.");
        if (info.Length > MaxFileBytes) throw new IconStudioException("Le fichier est trop volumineux (plus de 150 Mo).");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path); // lecture complète : le fichier n'est pas verrouillé ensuite
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IconStudioException("Impossible de lire le fichier (droits insuffisants ou fichier utilisé par un autre programme).", ex);
        }
        return Decode(bytes);
    }

    public static RgbaImage Decode(byte[] bytes)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes, writable: false),
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) throw new IconStudioException("L'image ne contient aucune vue.");

            // Pour une icône .ico, on prend la plus grande des tailles proposées.
            BitmapFrame frame = decoder is IconBitmapDecoder
                ? decoder.Frames.OrderByDescending(f => f.PixelWidth * f.PixelHeight).First()
                : decoder.Frames[0];

            BitmapSource source = frame;
            int maxSide = Math.Max(frame.PixelWidth, frame.PixelHeight);
            if (maxSide > MaxWorkingSide && decoder is not IconBitmapDecoder)
                source = DecodeReduced(bytes, frame.PixelWidth >= frame.PixelHeight);

            source = ApplyExifOrientation(source, ReadOrientation(frame));
            return ToRgba(source);
        }
        catch (IconStudioException) { throw; }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or COMException or ArgumentException or InvalidOperationException or OverflowException)
        {
            throw new IconStudioException("Ce fichier n'est pas une image reconnue, ou il est endommagé. Formats acceptés : PNG, JPEG, WebP, GIF, BMP, TIFF, ICO.", ex);
        }
    }

    /// <summary>Décodage directement à taille réduite (le décodeur JPEG le fait sans tout charger).</summary>
    private static BitmapSource DecodeReduced(byte[] bytes, bool landscape)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.StreamSource = new MemoryStream(bytes, writable: false);
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (landscape) img.DecodePixelWidth = MaxWorkingSide;
        else img.DecodePixelHeight = MaxWorkingSide;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static int ReadOrientation(BitmapFrame frame)
    {
        if (frame.Metadata is not BitmapMetadata meta) return 1;
        foreach (string query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
        {
            try
            {
                if (meta.ContainsQuery(query) && meta.GetQuery(query) is ushort value) return value;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or COMException)
            {
                // Format sans EXIF : orientation normale.
            }
        }
        return 1;
    }

    /// <summary>Remet droite une photo prise téléphone tourné (étiquette EXIF « Orientation »).</summary>
    private static BitmapSource ApplyExifOrientation(BitmapSource src, int orientation)
    {
        Transform? t = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
            8 => new RotateTransform(270),
            _ => null,
        };
        if (t is null) return src;
        var transformed = new TransformedBitmap(src, t);
        transformed.Freeze();
        return transformed;
    }

    /// <summary>Convertit n'importe quelle image WPF en tampon RGBA 8 bits (alpha droit).</summary>
    public static RgbaImage ToRgba(BitmapSource source, bool forceOpaqueIfAllTransparent = false)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        if (w <= 0 || h <= 0) throw new IconStudioException("L'image est vide.");
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        bool anyVisible = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]); // BGRA → RGBA
            if (pixels[i + 3] != 0) anyVisible = true;
        }
        // Certaines images copiées dans le presse-papiers ont un alpha à zéro partout : on les rend opaques.
        if (forceOpaqueIfAllTransparent && !anyVisible)
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return new RgbaImage(w, h, pixels);
    }

    /// <summary>Image affichable par WPF (gelée, donc utilisable depuis n'importe quel fil).</summary>
    public static BitmapSource ToBitmapSource(RgbaImage img)
    {
        var bgra = new byte[img.Pixels.Length];
        byte[] p = img.Pixels;
        for (int i = 0; i < p.Length; i += 4)
        {
            bgra[i] = p[i + 2]; bgra[i + 1] = p[i + 1]; bgra[i + 2] = p[i]; bgra[i + 3] = p[i + 3];
        }
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, bgra, img.Width * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// Lit le presse-papiers (à appeler sur le fil de l'interface). Renvoie soit un chemin de fichier,
    /// soit des octets d'image encodée (PNG, transparence conservée), soit une image déjà décodée.
    /// </summary>
    public static (string? filePath, byte[]? encoded, RgbaImage? decoded) ReadClipboard()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                foreach (string? file in Clipboard.GetFileDropList())
                    if (file is not null && IsSupported(file)) return (file, null, null);
            }
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
                return (null, png.ToArray(), null);
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource bitmap)
                return (null, null, ToRgba(bitmap, forceOpaqueIfAllTransparent: true));
        }
        catch (COMException ex)
        {
            throw new IconStudioException("Le presse-papiers est occupé par un autre programme. Réessayez dans un instant.", ex);
        }
        catch (ExternalException ex)
        {
            throw new IconStudioException("Impossible de lire le presse-papiers. Réessayez dans un instant.", ex);
        }
        return (null, null, null);
    }
}
