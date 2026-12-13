using IconStudio.Core.Background;
using IconStudio.Core.Imaging;

namespace IconStudio.Core.Ai;

/// <summary>
/// Détourage par IA (modèle de type U²-Net) + affinage classique des bords :
/// 1. prédiction basse résolution ; 2. agrandissement du masque ;
/// 3. filtre guidé pour coller aux contours réels ; 4. nettoyage des îles ;
/// 5. décontamination des couleurs de bord.
/// </summary>
public sealed class AiBackgroundRemover(ISegmentationModel model)
{
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    /// <summary>Prépare le tenseur d'entrée comme l'outil de référence (rembg) : redimension Lanczos, division par le max, normalisation ImageNet.</summary>
    public static float[] Preprocess(float[] r, float[] g, float[] b, int w, int h, int size, CancellationToken ct)
    {
        float[][] resized = Resampler.ResizePlanes([r, g, b], w, h, size, size, ResampleFilter.Lanczos3, ct);
        float max = 1e-6f;
        foreach (float[] plane in resized)
            foreach (float v in plane)
                if (v > max) max = v;
        int n = size * size;
        var input = new float[3 * n];
        for (int c = 0; c < 3; c++)
        {
            float[] s = resized[c];
            for (int i = 0; i < n; i++)
                input[c * n + i] = (Math.Clamp(s[i], 0f, 1f) / max - Mean[c]) / Std[c];
        }
        return input;
    }

    /// <summary>Renvoie l'image détourée (alpha droit).</summary>
    public RgbaImage Remove(RgbaImage source, CancellationToken ct)
    {
        int w = source.Width, h = source.Height, n = w * h;
        // Couleurs droites ; un pixel déjà semi-transparent est vu sur fond blanc par le modèle.
        var r = new float[n]; var g = new float[n]; var b = new float[n];
        var srcAlpha = new float[n];
        byte[] p = source.Pixels;
        for (int i = 0, j = 0; i < n; i++, j += 4)
        {
            float a = p[j + 3] / 255f;
            srcAlpha[i] = a;
            r[i] = (p[j] / 255f) * a + (1f - a);
            g[i] = (p[j + 1] / 255f) * a + (1f - a);
            b[i] = (p[j + 2] / 255f) * a + (1f - a);
        }

        int size = model.InputSize;
        float[] input = Preprocess(r, g, b, w, h, size, ct);
        ct.ThrowIfCancellationRequested();
        float[] raw = model.Predict(input, ct);
        if (raw.Length < size * size)
            throw new IconStudioException("Le modèle de détourage a renvoyé un résultat inattendu.");

        // Normalisation min-max (comme l'outil de référence).
        float mi = float.MaxValue, ma = float.MinValue;
        for (int i = 0; i < size * size; i++) { mi = Math.Min(mi, raw[i]); ma = Math.Max(ma, raw[i]); }
        float range = ma - mi;
        var small = new float[size * size];
        if (range > 1e-6f)
            for (int i = 0; i < small.Length; i++) small[i] = (raw[i] - mi) / range;

        float[] mask = Resampler.ResizePlane(small, size, size, w, h, ResampleFilter.Bilinear, ct);
        float[] alpha = RefineMask(mask, r, g, b, w, h, ct);
        for (int i = 0; i < n; i++) alpha[i] *= srcAlpha[i];

        var (fr, fg, fb) = Filters.EstimateForeground(r, g, b, alpha, w, h, ct);
        return PlanarImage.FromStraight(w, h, fr, fg, fb, alpha).ToRgba();
    }

    /// <summary>Affinage du masque agrandi (indépendant du modèle, donc testable).</summary>
    public static float[] RefineMask(float[] mask, float[] r, float[] g, float[] b, int w, int h, CancellationToken ct)
    {
        int n = w * h;
        float[] guide = Filters.Luminance(r, g, b);
        int radius = Math.Max(2, Math.Min(w, h) / 160);
        float[] refined = Filters.GuidedFilter(guide, mask, w, h, radius, 1e-3f, ct);
        for (int i = 0; i < n; i++)
        {
            // Léger contraste : supprime les voiles très faibles, solidifie le sujet.
            refined[i] = Math.Clamp((refined[i] - 0.06f) / 0.88f, 0f, 1f);
        }
        MaskCleanup.RemoveSmallIslands(refined, w, h, Math.Max(4, n / 20000), ct);
        return refined;
    }
}
