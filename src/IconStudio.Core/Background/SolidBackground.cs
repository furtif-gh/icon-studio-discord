using IconStudio.Core.Imaging;

namespace IconStudio.Core.Background;

/// <summary>Résultat de l'analyse du bord de l'image.</summary>
/// <param name="Color">Couleur dominante du bord (médiane).</param>
/// <param name="Tolerance">Écart de couleur (0..441) en dessous duquel un pixel est considéré comme du fond.</param>
/// <param name="UniformFraction">Part des pixels du bord proches de cette couleur (0..1).</param>
public readonly record struct BorderAnalysis(Rgb Color, float Tolerance, double UniformFraction)
{
    /// <summary>Le fond est jugé « uni » si au moins 90 % du bord a la même couleur.</summary>
    public bool IsUniform => UniformFraction >= 0.90;
}

/// <summary>
/// Détection et suppression d'un fond de couleur unie (logos, dessins sur fond blanc…).
/// Méthode déterministe, instantanée et sans IA : remplissage depuis les bords, puis
/// calcul d'un alpha progressif sur la bordure pour garder un anticrénelage propre.
/// </summary>
public static class SolidBackground
{
    private const float InlierDistance = 32f;

    public static BorderAnalysis AnalyzeBorder(RgbaImage img)
    {
        int w = img.Width, h = img.Height;
        int t = Math.Max(1, Math.Min(w, h) / 100); // épaisseur de l'anneau analysé
        var hr = new int[256]; var hg = new int[256]; var hb = new int[256];
        var samples = new List<int>(2 * t * (w + h));
        byte[] p = img.Pixels;

        for (int y = 0; y < h; y++)
        {
            bool rowInRing = y < t || y >= h - t;
            for (int x = 0; x < w; x++)
            {
                if (!rowInRing && x >= t && x < w - t) { x = w - t - 1; continue; }
                int j = (y * w + x) * 4;
                hr[p[j]]++; hg[p[j + 1]]++; hb[p[j + 2]]++;
                samples.Add(j);
            }
        }

        var median = new Rgb(Median(hr, samples.Count), Median(hg, samples.Count), Median(hb, samples.Count));
        int inliers = 0;
        double sumSq = 0;
        foreach (int j in samples)
        {
            float d = Distance(p[j], p[j + 1], p[j + 2], median);
            if (d <= InlierDistance) { inliers++; sumSq += d * d; }
        }
        double fraction = samples.Count == 0 ? 0 : (double)inliers / samples.Count;
        double noise = inliers == 0 ? 0 : Math.Sqrt(sumSq / inliers);
        // Tolérance adaptée au bruit (compression JPEG, dégradés légers).
        float tolerance = (float)Math.Clamp(3.0 * noise + 26.0, 30.0, 80.0);
        return new BorderAnalysis(median, tolerance, fraction);
    }

    private static byte Median(int[] hist, int total)
    {
        int half = (total + 1) / 2, acc = 0;
        for (int v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc >= half) return (byte)v;
        }
        return 255;
    }

    public static float Distance(byte r, byte g, byte b, Rgb c)
    {
        int dr = r - c.R, dg = g - c.G, db = b - c.B;
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    /// <summary>
    /// Supprime le fond de couleur <paramref name="bg"/>. Renvoie une image à alpha droit.
    /// </summary>
    /// <param name="removeEnclosed">Si vrai, retire aussi les zones de couleur du fond enfermées dans le sujet
    /// (intérieur d'un « O », par exemple). Sinon, seul le fond relié aux bords est retiré.</param>
    public static RgbaImage Remove(RgbaImage img, Rgb bg, float tolerance, bool removeEnclosed, CancellationToken ct = default)
    {
        int w = img.Width, h = img.Height, n = w * h;
        byte[] p = img.Pixels;
        var dist = new float[n];
        for (int i = 0, j = 0; i < n; i++, j += 4) dist[i] = Distance(p[j], p[j + 1], p[j + 2], bg);

        // 1) Région de fond.
        var region = new bool[n];
        if (removeEnclosed)
        {
            for (int i = 0; i < n; i++) region[i] = dist[i] < tolerance;
        }
        else
        {
            FloodFromBorder(dist, w, h, tolerance, region, ct);
        }

        // 2) Bande de 2 pixels autour de la région : c'est là que se trouve l'anticrénelage.
        var band = new byte[n]; // 0 = loin, 1..2 = distance (en pixels) à la région
        ComputeBand(region, w, h, 2, band);

        ct.ThrowIfCancellationRequested();
        var dst = new RgbaImage(w, h);
        byte[] o = dst.Pixels;
        for (int i = 0, j = 0; i < n; i++, j += 4)
        {
            if (region[i])
            {
                continue; // fond : totalement transparent (déjà 0)
            }
            if (band[i] == 0)
            {
                o[j] = p[j]; o[j + 1] = p[j + 1]; o[j + 2] = p[j + 2]; o[j + 3] = p[j + 3];
                continue;
            }
            // Pixel de bord (anticrénelage) : on l'explique comme un mélange
            // « couleur du sujet voisin + couleur du fond » et on en déduit l'alpha.
            float a;
            if (TryInteriorColor(p, region, band, w, h, i % w, i / w, out float fr, out float fg, out float fb)
                && SquaredDistance(fr, fg, fb, bg) >= 400f)
            {
                float dr = fr - bg.R, dg = fg - bg.G, db = fb - bg.B;
                float cr = p[j] - bg.R, cg = p[j + 1] - bg.G, cb = p[j + 2] - bg.B;
                a = (cr * dr + cg * dg + cb * db) / (dr * dr + dg * dg + db * db);
                a = Math.Clamp(a, 0f, 1f);
                if (a < 0.03f) continue;
                if (a < 0.25f)
                {
                    // Très transparent : la couleur « démélangée » serait trop bruitée, on prend celle du sujet.
                    o[j] = (byte)(fr + 0.5f); o[j + 1] = (byte)(fg + 0.5f); o[j + 2] = (byte)(fb + 0.5f);
                    o[j + 3] = PlanarImage.ToByte(a * (p[j + 3] / 255f));
                    continue;
                }
            }
            else
            {
                // Trait trop fin pour avoir un « intérieur » : alpha minimal (principe « couleur vers alpha »).
                a = ColorToAlpha(p[j], p[j + 1], p[j + 2], bg);
                a = Math.Clamp((a - 0.03f) / 0.97f, 0f, 1f); // ignore le bruit très faible
                if (a <= 0f) continue;
            }
            o[j] = Unmix(p[j], bg.R, a);
            o[j + 1] = Unmix(p[j + 1], bg.G, a);
            o[j + 2] = Unmix(p[j + 2], bg.B, a);
            o[j + 3] = PlanarImage.ToByte(a * (p[j + 3] / 255f));
        }
        return dst;
    }

    private static float SquaredDistance(float r, float g, float b, Rgb c)
    {
        float dr = r - c.R, dg = g - c.G, db = b - c.B;
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>Couleur moyenne des pixels « intérieurs » du sujet dans un voisinage de 3 pixels.</summary>
    private static bool TryInteriorColor(byte[] p, bool[] region, byte[] band, int w, int h, int x, int y,
        out float r, out float g, out float b)
    {
        const int radius = 3;
        float sr = 0, sg = 0, sb = 0;
        int count = 0;
        for (int ny = Math.Max(0, y - radius); ny <= Math.Min(h - 1, y + radius); ny++)
        {
            for (int nx = Math.Max(0, x - radius); nx <= Math.Min(w - 1, x + radius); nx++)
            {
                int k = ny * w + nx;
                if (region[k] || band[k] != 0) continue;
                int j = k * 4;
                sr += p[j]; sg += p[j + 1]; sb += p[j + 2];
                count++;
            }
        }
        if (count == 0) { r = g = b = 0; return false; }
        r = sr / count; g = sg / count; b = sb / count;
        return true;
    }

    /// <summary>Alpha minimal tel que C = a·F + (1−a)·B avec F dans [0,255] (principe « couleur vers alpha »).</summary>
    public static float ColorToAlpha(byte r, byte g, byte b, Rgb bg)
    {
        float a = Channel(r, bg.R);
        a = Math.Max(a, Channel(g, bg.G));
        a = Math.Max(a, Channel(b, bg.B));
        return a;

        static float Channel(byte c, byte k)
        {
            if (c > k) return (c - k) / (float)(255 - k);
            if (c < k) return (k - c) / (float)k;
            return 0f;
        }
    }

    private static byte Unmix(byte c, byte bg, float a)
    {
        float f = bg + (c - bg) / a;
        return (byte)Math.Clamp((int)(f + 0.5f), 0, 255);
    }

    private static void FloodFromBorder(float[] dist, int w, int h, float tol, bool[] region, CancellationToken ct)
    {
        var queue = new int[w * h];
        int head = 0, tail = 0;
        void Seed(int i)
        {
            if (!region[i] && dist[i] < tol) { region[i] = true; queue[tail++] = i; }
        }
        for (int x = 0; x < w; x++) { Seed(x); Seed((h - 1) * w + x); }
        for (int y = 0; y < h; y++) { Seed(y * w); Seed(y * w + w - 1); }

        while (head < tail)
        {
            if ((head & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            int i = queue[head++];
            int x = i % w, y = i / w;
            if (x > 0) Seed(i - 1);
            if (x < w - 1) Seed(i + 1);
            if (y > 0) Seed(i - w);
            if (y < h - 1) Seed(i + w);
        }
    }

    /// <summary>Distance (8-connexité, plafonnée à maxDist) des pixels hors région à la région.</summary>
    internal static void ComputeBand(bool[] region, int w, int h, int maxDist, byte[] band)
    {
        var current = new List<int>();
        for (int i = 0; i < region.Length; i++)
        {
            if (region[i]) current.Add(i);
        }
        var visited = (bool[])region.Clone();
        for (int d = 1; d <= maxDist && current.Count > 0; d++)
        {
            var next = new List<int>();
            foreach (int i in current)
            {
                int x = i % w, y = i / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= w) continue;
                        int k = ny * w + nx;
                        if (visited[k]) continue;
                        visited[k] = true;
                        band[k] = (byte)d;
                        next.Add(k);
                    }
                }
            }
            current = next;
        }
    }
}
