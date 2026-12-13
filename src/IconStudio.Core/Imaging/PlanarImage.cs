namespace IconStudio.Core.Imaging;

/// <summary>
/// Image de travail en virgule flottante (0..1), un tableau par canal.
/// Les couleurs sont stockées PRÉMULTIPLIÉES par l'alpha : c'est indispensable pour
/// redimensionner sans « halo » de couleur venant des zones transparentes.
/// </summary>
public sealed class PlanarImage
{
    public int Width { get; }
    public int Height { get; }
    public float[] R { get; }
    public float[] G { get; }
    public float[] B { get; }
    public float[] A { get; }

    public PlanarImage(int width, int height)
        : this(width, height, new float[Check(width, height)], new float[width * height],
               new float[width * height], new float[width * height])
    {
    }

    public PlanarImage(int width, int height, float[] r, float[] g, float[] b, float[] a)
    {
        int n = Check(width, height);
        if (r.Length != n || g.Length != n || b.Length != n || a.Length != n)
            throw new ArgumentException("Taille des plans incohérente.");
        Width = width; Height = height; R = r; G = g; B = b; A = a;
    }

    private static int Check(int w, int h)
    {
        if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException(nameof(w), "Dimensions invalides.");
        long n = (long)w * h;
        if (n > int.MaxValue / 4) throw new ArgumentOutOfRangeException(nameof(w), "Image trop grande.");
        return (int)n;
    }

    public int PixelCount => Width * Height;

    /// <summary>Convertit une image 8 bits (alpha droit) en image prémultipliée.</summary>
    public static PlanarImage FromRgba(RgbaImage src)
    {
        var img = new PlanarImage(src.Width, src.Height);
        byte[] p = src.Pixels;
        const float k = 1f / 255f;
        for (int i = 0, j = 0; i < img.PixelCount; i++, j += 4)
        {
            float a = p[j + 3] * k;
            img.R[i] = p[j] * k * a;
            img.G[i] = p[j + 1] * k * a;
            img.B[i] = p[j + 2] * k * a;
            img.A[i] = a;
        }
        return img;
    }

    /// <summary>Construit une image prémultipliée à partir de couleurs droites et d'un alpha.</summary>
    public static PlanarImage FromStraight(int w, int h, float[] r, float[] g, float[] b, float[] a)
    {
        var img = new PlanarImage(w, h);
        for (int i = 0; i < img.PixelCount; i++)
        {
            float al = Math.Clamp(a[i], 0f, 1f);
            img.A[i] = al;
            img.R[i] = Math.Clamp(r[i], 0f, 1f) * al;
            img.G[i] = Math.Clamp(g[i], 0f, 1f) * al;
            img.B[i] = Math.Clamp(b[i], 0f, 1f) * al;
        }
        return img;
    }

    /// <summary>Revient à une image 8 bits à alpha droit (arrondi au plus proche).</summary>
    public RgbaImage ToRgba()
    {
        var dst = new RgbaImage(Width, Height);
        byte[] p = dst.Pixels;
        for (int i = 0, j = 0; i < PixelCount; i++, j += 4)
        {
            float a = Math.Clamp(A[i], 0f, 1f);
            byte ab = ToByte(a);
            if (ab == 0)
            {
                // Pixel invisible : couleur neutre pour un PNG plus compact.
                p[j] = p[j + 1] = p[j + 2] = p[j + 3] = 0;
                continue;
            }
            float inv = 1f / a;
            p[j] = ToByte(R[i] * inv);
            p[j + 1] = ToByte(G[i] * inv);
            p[j + 2] = ToByte(B[i] * inv);
            p[j + 3] = ab;
        }
        return dst;
    }

    /// <summary>Couleurs droites (non prémultipliées). Les pixels transparents reçoivent 0.</summary>
    public (float[] r, float[] g, float[] b) GetStraightColors()
    {
        int n = PixelCount;
        var r = new float[n]; var g = new float[n]; var b = new float[n];
        for (int i = 0; i < n; i++)
        {
            float a = A[i];
            if (a <= 1e-4f) continue;
            float inv = 1f / a;
            r[i] = Math.Min(1f, R[i] * inv);
            g[i] = Math.Min(1f, G[i] * inv);
            b[i] = Math.Min(1f, B[i] * inv);
        }
        return (r, g, b);
    }

    /// <summary>Garantit 0 ≤ couleur ≤ alpha ≤ 1 (après un filtre qui peut déborder).</summary>
    public void ClampPremultiplied()
    {
        for (int i = 0; i < PixelCount; i++)
        {
            float a = Math.Clamp(A[i], 0f, 1f);
            A[i] = a;
            R[i] = Math.Clamp(R[i], 0f, a);
            G[i] = Math.Clamp(G[i], 0f, a);
            B[i] = Math.Clamp(B[i], 0f, a);
        }
    }

    /// <summary>Copie d'une zone rectangulaire.</summary>
    public PlanarImage Crop(PixelRect rect)
    {
        if (rect.IsEmpty || rect.X < 0 || rect.Y < 0 || rect.X + rect.Width > Width || rect.Y + rect.Height > Height)
            throw new ArgumentOutOfRangeException(nameof(rect), "Zone hors de l'image.");
        var dst = new PlanarImage(rect.Width, rect.Height);
        for (int y = 0; y < rect.Height; y++)
        {
            int s = (rect.Y + y) * Width + rect.X;
            int d = y * rect.Width;
            Array.Copy(R, s, dst.R, d, rect.Width);
            Array.Copy(G, s, dst.G, d, rect.Width);
            Array.Copy(B, s, dst.B, d, rect.Width);
            Array.Copy(A, s, dst.A, d, rect.Width);
        }
        return dst;
    }

    /// <summary>Vrai si un pixel au moins n'est pas totalement opaque.</summary>
    public bool HasAnyTransparency()
    {
        foreach (float a in A)
            if (a < 0.996f) return true;
        return false;
    }

    internal static byte ToByte(float v)
    {
        int x = (int)(v * 255f + 0.5f);
        return (byte)(x < 0 ? 0 : x > 255 ? 255 : x);
    }
}
