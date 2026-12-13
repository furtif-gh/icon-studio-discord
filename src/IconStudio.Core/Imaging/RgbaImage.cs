namespace IconStudio.Core.Imaging;

/// <summary>
/// Image 8 bits par canal, ordre R, G, B, A, alpha « droit » (non prémultiplié).
/// C'est le format d'échange entre l'interface, le cœur et l'encodeur PNG.
/// </summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Les dimensions doivent être positives.");
        long size = (long)width * height * 4;
        if (size > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "Image trop grande.");
        if (pixels is not null && pixels.Length != size)
            throw new ArgumentException("La taille du tampon ne correspond pas aux dimensions.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[size];
    }

    /// <summary>Vrai si au moins une fraction <paramref name="minFraction"/> des pixels est (presque) transparente.</summary>
    public bool HasTransparency(double minFraction = 0.01, byte threshold = 16)
    {
        long count = 0;
        long needed = (long)Math.Ceiling((long)Width * Height * minFraction);
        if (needed < 1) needed = 1;
        byte[] p = Pixels;
        for (int i = 3; i < p.Length; i += 4)
        {
            if (p[i] < threshold && ++count >= needed) return true;
        }
        return false;
    }

    /// <summary>Vrai si tous les pixels sont totalement opaques.</summary>
    public bool IsFullyOpaque()
    {
        byte[] p = Pixels;
        for (int i = 3; i < p.Length; i += 4)
            if (p[i] != 255) return false;
        return true;
    }

    public RgbaImage Clone() => new(Width, Height, (byte[])Pixels.Clone());

    /// <summary>Copie d'une zone rectangulaire.</summary>
    public RgbaImage Crop(PixelRect rect)
    {
        if (rect.IsEmpty || rect.X < 0 || rect.Y < 0 || rect.X + rect.Width > Width || rect.Y + rect.Height > Height)
            throw new ArgumentOutOfRangeException(nameof(rect), "Zone hors de l'image.");
        var dst = new RgbaImage(rect.Width, rect.Height);
        for (int y = 0; y < rect.Height; y++)
            Buffer.BlockCopy(Pixels, ((rect.Y + y) * Width + rect.X) * 4, dst.Pixels, y * rect.Width * 4, rect.Width * 4);
        return dst;
    }
}

/// <summary>Couleur RGB 8 bits.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    /// <summary>Lit une couleur « #RRGGBB » ou « RRGGBB ». Renvoie faux si le texte est invalide.</summary>
    public static bool TryParseHex(string? text, out Rgb color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        ReadOnlySpan<char> s = text.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#') s = s[1..];
        if (s.Length == 3)
        {
            // Forme courte #RGB.
            Span<char> expanded = stackalloc char[6] { s[0], s[0], s[1], s[1], s[2], s[2] };
            return TryParseHex(new string(expanded), out color);
        }
        if (s.Length != 6) return false;
        if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int value))
            return false;
        color = new Rgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>Rectangle entier (coordonnées en pixels, largeur et hauteur exclusives).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}
