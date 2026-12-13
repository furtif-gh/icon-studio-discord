namespace IconStudio.Core.Imaging;

public enum ResampleFilter
{
    /// <summary>Lanczos 3 lobes : le plus net, idéal pour réduire une image.</summary>
    Lanczos3,
    /// <summary>Bilinéaire : doux, sans rebond (utile pour les masques).</summary>
    Bilinear,
    /// <summary>Moyenne de surface : réduction propre du pixel art.</summary>
    Box,
}

/// <summary>
/// Redimensionnement séparable (horizontal puis vertical) avec poids précalculés.
/// Complexité O(largeur × hauteur × taille du noyau), parallélisé par lignes.
/// </summary>
public static class Resampler
{
    private sealed class AxisWeights
    {
        public required int[] Start;
        public required int[] Count;
        public required float[] Weights; // Count max × taille destination
        public required int Stride;
    }

    public static PlanarImage Resize(PlanarImage src, int dstWidth, int dstHeight,
        ResampleFilter filter = ResampleFilter.Lanczos3, CancellationToken ct = default)
    {
        if (dstWidth <= 0 || dstHeight <= 0) throw new ArgumentOutOfRangeException(nameof(dstWidth));
        float[][] planes = ResizePlanes([src.R, src.G, src.B, src.A], src.Width, src.Height, dstWidth, dstHeight, filter, ct);
        var dst = new PlanarImage(dstWidth, dstHeight, planes[0], planes[1], planes[2], planes[3]);
        dst.ClampPremultiplied(); // Lanczos peut produire de légers dépassements
        return dst;
    }

    public static float[] ResizePlane(float[] src, int srcWidth, int srcHeight, int dstWidth, int dstHeight,
        ResampleFilter filter, CancellationToken ct = default)
        => ResizePlanes([src], srcWidth, srcHeight, dstWidth, dstHeight, filter, ct)[0];

    public static float[][] ResizePlanes(float[][] planes, int sw, int sh, int dw, int dh,
        ResampleFilter filter, CancellationToken ct = default)
    {
        foreach (var p in planes)
            if (p.Length != sw * sh) throw new ArgumentException("Plan de taille incorrecte.");

        if (sw == dw && sh == dh)
            return planes.Select(p => (float[])p.Clone()).ToArray();

        AxisWeights wx = ComputeWeights(sw, dw, filter);
        AxisWeights wy = ComputeWeights(sh, dh, filter);
        var po = Parallelism.Options(ct);
        var result = new float[planes.Length][];

        for (int c = 0; c < planes.Length; c++)
        {
            float[] s = planes[c];
            // Passe horizontale : sw×sh → dw×sh
            var tmp = new float[dw * sh];
            Parallel.For(0, sh, po, y =>
            {
                int srow = y * sw, drow = y * dw;
                for (int x = 0; x < dw; x++)
                {
                    int start = wx.Start[x], count = wx.Count[x], wo = x * wx.Stride;
                    float acc = 0f;
                    for (int k = 0; k < count; k++) acc += s[srow + start + k] * wx.Weights[wo + k];
                    tmp[drow + x] = acc;
                }
            });
            // Passe verticale : dw×sh → dw×dh
            var d = new float[dw * dh];
            Parallel.For(0, dh, po, y =>
            {
                int start = wy.Start[y], count = wy.Count[y], wo = y * wy.Stride;
                int drow = y * dw;
                for (int x = 0; x < dw; x++)
                {
                    float acc = 0f;
                    int idx = start * dw + x;
                    for (int k = 0; k < count; k++, idx += dw) acc += tmp[idx] * wy.Weights[wo + k];
                    d[drow + x] = acc;
                }
            });
            result[c] = d;
        }
        return result;
    }

    /// <summary>Agrandissement « pixel art » : chaque pixel devient un carré de factor×factor.</summary>
    public static PlanarImage NearestInteger(PlanarImage src, int factor)
    {
        if (factor < 1) throw new ArgumentOutOfRangeException(nameof(factor));
        if (factor == 1) return src.Crop(new PixelRect(0, 0, src.Width, src.Height));
        int dw = src.Width * factor, dh = src.Height * factor;
        var dst = new PlanarImage(dw, dh);
        float[][] sp = [src.R, src.G, src.B, src.A];
        float[][] dp = [dst.R, dst.G, dst.B, dst.A];
        for (int y = 0; y < dh; y++)
        {
            int sy = y / factor;
            for (int x = 0; x < dw; x++)
            {
                int si = sy * src.Width + x / factor, di = y * dw + x;
                for (int c = 0; c < 4; c++) dp[c][di] = sp[c][si];
            }
        }
        return dst;
    }

    private static double Kernel(ResampleFilter f, double x)
    {
        x = Math.Abs(x);
        switch (f)
        {
            case ResampleFilter.Lanczos3:
                if (x < 1e-8) return 1.0;
                if (x >= 3.0) return 0.0;
                double px = Math.PI * x;
                return 3.0 * Math.Sin(px) * Math.Sin(px / 3.0) / (px * px);
            case ResampleFilter.Bilinear:
                return x < 1.0 ? 1.0 - x : 0.0;
            default: // Box
                return x <= 0.5 ? 1.0 : 0.0;
        }
    }

    private static double Support(ResampleFilter f) => f switch
    {
        ResampleFilter.Lanczos3 => 3.0,
        ResampleFilter.Bilinear => 1.0,
        _ => 0.5,
    };

    private static AxisWeights ComputeWeights(int srcSize, int dstSize, ResampleFilter filter)
    {
        double scale = (double)dstSize / srcSize;
        double filterScale = scale < 1.0 ? 1.0 / scale : 1.0; // élargir le noyau en réduction (anti-crénelage)
        double support = Support(filter) * filterScale;
        int stride = (int)Math.Ceiling(support) * 2 + 2;
        var start = new int[dstSize];
        var count = new int[dstSize];
        var weights = new float[dstSize * stride];
        var tmp = new double[stride];

        for (int i = 0; i < dstSize; i++)
        {
            double center = (i + 0.5) / scale;
            int left = Math.Max(0, (int)Math.Floor(center - support));
            int right = Math.Min(srcSize - 1, (int)Math.Ceiling(center + support));
            int n = Math.Min(stride, right - left + 1);
            double sum = 0;
            for (int k = 0; k < n; k++)
            {
                double w = Kernel(filter, (left + k + 0.5 - center) / filterScale);
                tmp[k] = w;
                sum += w;
            }
            if (Math.Abs(sum) < 1e-12)
            {
                // Cas extrême (noyau Box très étroit) : on prend le pixel le plus proche.
                int nearest = Math.Clamp((int)center, 0, srcSize - 1);
                start[i] = nearest; count[i] = 1; weights[i * stride] = 1f;
                continue;
            }
            // Retire les poids nuls en bordure pour accélérer la boucle interne.
            int first = 0, last = n - 1;
            while (first < last && tmp[first] == 0) first++;
            while (last > first && tmp[last] == 0) last--;
            start[i] = left + first;
            count[i] = last - first + 1;
            for (int k = first; k <= last; k++) weights[i * stride + k - first] = (float)(tmp[k] / sum);
        }
        return new AxisWeights { Start = start, Count = count, Weights = weights, Stride = stride };
    }
}

/// <summary>Réglage commun du parallélisme : on laisse toujours un cœur libre pour le reste du système.</summary>
public static class Parallelism
{
    public static int Workers { get; } = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

    public static ParallelOptions Options(CancellationToken ct) =>
        new() { MaxDegreeOfParallelism = Workers, CancellationToken = ct };
}
