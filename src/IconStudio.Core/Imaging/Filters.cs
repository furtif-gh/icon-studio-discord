namespace IconStudio.Core.Imaging;

/// <summary>Filtres de base en temps linéaire (indépendant du rayon).</summary>
public static class Filters
{
    /// <summary>
    /// Flou « boîte » de rayon r (fenêtre 2r+1), bords répliqués.
    /// Coût O(n) quel que soit le rayon grâce aux sommes glissantes.
    /// </summary>
    public static float[] BoxBlur(float[] src, int w, int h, int r, CancellationToken ct = default)
    {
        if (r <= 0) return (float[])src.Clone();
        var po = Parallelism.Options(ct);
        var tmp = new float[w * h];
        var dst = new float[w * h];
        float norm = 1f / (2 * r + 1);

        Parallel.For(0, h, po, y =>
        {
            int row = y * w;
            double acc = 0;
            for (int k = -r; k <= r; k++) acc += src[row + Math.Clamp(k, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                tmp[row + x] = (float)(acc * norm);
                int add = Math.Min(x + r + 1, w - 1);
                int rem = Math.Max(x - r, 0);
                acc += src[row + add] - src[row + rem];
            }
        });
        Parallel.For(0, w, po, x =>
        {
            double acc = 0;
            for (int k = -r; k <= r; k++) acc += tmp[Math.Clamp(k, 0, h - 1) * w + x];
            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = (float)(acc * norm);
                int add = Math.Min(y + r + 1, h - 1);
                int rem = Math.Max(y - r, 0);
                acc += tmp[add * w + x] - tmp[rem * w + x];
            }
        });
        return dst;
    }

    /// <summary>
    /// Filtre guidé (He et al., 2010) : affine le masque <paramref name="p"/> pour qu'il épouse
    /// les contours de l'image guide <paramref name="guide"/>. Coût O(n).
    /// </summary>
    public static float[] GuidedFilter(float[] guide, float[] p, int w, int h, int r, float eps, CancellationToken ct = default)
    {
        int n = w * h;
        var ip = new float[n];
        var ii = new float[n];
        for (int i = 0; i < n; i++) { ip[i] = guide[i] * p[i]; ii[i] = guide[i] * guide[i]; }

        float[] meanI = BoxBlur(guide, w, h, r, ct);
        float[] meanP = BoxBlur(p, w, h, r, ct);
        float[] corrIp = BoxBlur(ip, w, h, r, ct);
        float[] corrII = BoxBlur(ii, w, h, r, ct);

        var a = ip; // réutilisation des tampons
        var b = ii;
        for (int i = 0; i < n; i++)
        {
            float varI = corrII[i] - meanI[i] * meanI[i];
            float covIp = corrIp[i] - meanI[i] * meanP[i];
            a[i] = covIp / (varI + eps);
            b[i] = meanP[i] - a[i] * meanI[i];
        }
        float[] meanA = BoxBlur(a, w, h, r, ct);
        float[] meanB = BoxBlur(b, w, h, r, ct);
        var q = new float[n];
        for (int i = 0; i < n; i++) q[i] = Math.Clamp(meanA[i] * guide[i] + meanB[i], 0f, 1f);
        return q;
    }

    /// <summary>Luminance (Rec. 709) de couleurs droites.</summary>
    public static float[] Luminance(float[] r, float[] g, float[] b)
    {
        var l = new float[r.Length];
        for (int i = 0; i < l.Length; i++) l[i] = 0.2126f * r[i] + 0.7152f * g[i] + 0.0722f * b[i];
        return l;
    }

    /// <summary>
    /// Masque flou léger (netteté) sur une image prémultipliée. L'alpha n'est pas modifié.
    /// Noyau 3×3 [1 2 1] : rapide et sans halo visible à faible dose.
    /// </summary>
    public static void Sharpen(PlanarImage img, float amount, CancellationToken ct = default)
    {
        if (amount <= 0f) return;
        int w = img.Width, h = img.Height;
        if (w < 3 || h < 3) return;
        foreach (float[] plane in new[] { img.R, img.G, img.B })
        {
            ct.ThrowIfCancellationRequested();
            float[] blurred = Blur121(plane, w, h);
            for (int i = 0; i < plane.Length; i++)
                plane[i] += amount * (plane[i] - blurred[i]);
        }
        img.ClampPremultiplied();
    }

    private static float[] Blur121(float[] s, int w, int h)
    {
        var tmp = new float[w * h];
        var dst = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float l = s[row + Math.Max(x - 1, 0)], c = s[row + x], r = s[row + Math.Min(x + 1, w - 1)];
                tmp[row + x] = (l + 2 * c + r) * 0.25f;
            }
        }
        for (int y = 0; y < h; y++)
        {
            int up = Math.Max(y - 1, 0) * w, mid = y * w, dn = Math.Min(y + 1, h - 1) * w;
            for (int x = 0; x < w; x++)
                dst[mid + x] = (tmp[up + x] + 2 * tmp[mid + x] + tmp[dn + x]) * 0.25f;
        }
        return dst;
    }

    /// <summary>
    /// Estimation de la couleur de premier plan (« décontamination » des bords) par
    /// « blur fusion » (Forte &amp; Pitié, 2021). Retire la teinte du fond d'origine qui
    /// reste mélangée dans les pixels semi-transparents (liseré blanc, vert…).
    /// Entrées et sorties en couleurs droites 0..1.
    /// </summary>
    public static (float[] r, float[] g, float[] b) EstimateForeground(
        float[] r, float[] g, float[] b, float[] alpha, int w, int h, CancellationToken ct = default)
    {
        int minSide = Math.Min(w, h);
        int r1 = Math.Clamp(minSide / 20, 4, 90);
        int r2 = Math.Clamp(minSide / 200, 2, 6);

        float[][] image = [r, g, b];
        float[][] f = [(float[])r.Clone(), (float[])g.Clone(), (float[])b.Clone()];
        float[][] bg = [(float[])r.Clone(), (float[])g.Clone(), (float[])b.Clone()];

        foreach (int radius in new[] { r1, r2 })
        {
            ct.ThrowIfCancellationRequested();
            (f, bg) = BlurFusion(image, f, bg, alpha, w, h, radius, ct);
        }
        return (f[0], f[1], f[2]);
    }

    private static (float[][] f, float[][] b) BlurFusion(float[][] image, float[][] f, float[][] bgIn,
        float[] alpha, int w, int h, int radius, CancellationToken ct)
    {
        int n = w * h;
        float[] blurredAlpha = BoxBlur(alpha, w, h, radius, ct);
        var outF = new float[3][];
        var outB = new float[3][];
        var tmp = new float[n];
        for (int c = 0; c < 3; c++)
        {
            for (int i = 0; i < n; i++) tmp[i] = f[c][i] * alpha[i];
            float[] bfa = BoxBlur(tmp, w, h, radius, ct);
            for (int i = 0; i < n; i++) tmp[i] = bgIn[c][i] * (1f - alpha[i]);
            float[] bb1a = BoxBlur(tmp, w, h, radius, ct);

            var nf = new float[n];
            var nb = new float[n];
            for (int i = 0; i < n; i++)
            {
                float blurredF = bfa[i] / (blurredAlpha[i] + 1e-5f);
                float blurredB = bb1a[i] / ((1f - blurredAlpha[i]) + 1e-5f);
                float a = alpha[i];
                float v = blurredF + a * (image[c][i] - a * blurredF - (1f - a) * blurredB);
                nf[i] = Math.Clamp(v, 0f, 1f);
                nb[i] = Math.Clamp(blurredB, 0f, 1f);
            }
            outF[c] = nf;
            outB[c] = nb;
        }
        return (outF, outB);
    }
}
