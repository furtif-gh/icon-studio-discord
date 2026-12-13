using IconStudio.Core.Ai;
using IconStudio.Core.Imaging;

namespace IconStudio.Core.Pipeline;

/// <summary>Une passe d'agrandissement IA (×4) qui respecte la transparence.</summary>
public static class Enhancer
{
    public static PlanarImage UpscalePass(PlanarImage src, TiledUpscaler upscaler, string label,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        int w = src.Width, h = src.Height, n = w * h;
        bool hasAlpha = src.HasAnyTransparency();
        var (r, g, b) = src.GetStraightColors();

        if (hasAlpha)
        {
            // Les zones transparentes n'ont pas de couleur fiable : on y « étale » les couleurs du sujet
            // pour que le modèle ne crée pas de liseré sombre ou clair sur les bords.
            float[] den = Filters.BoxBlur(src.A, w, h, 4, ct);
            foreach (float[] plane in new[] { r, g, b })
            {
                var weighted = new float[n];
                for (int i = 0; i < n; i++) weighted[i] = plane[i] * src.A[i];
                float[] num = Filters.BoxBlur(weighted, w, h, 4, ct);
                for (int i = 0; i < n; i++)
                {
                    float a = src.A[i];
                    if (a >= 0.5f) continue;
                    float fill = den[i] > 1e-4f ? num[i] / den[i] : plane[i];
                    float t = a / 0.5f;
                    plane[i] = plane[i] * t + fill * (1f - t);
                }
            }
        }

        IProgress<double> report = new InlineProgress(f => progress?.Report(new ProgressInfo(label, f)));
        float[][] up = upscaler.Upscale([r, g, b], w, h, report, ct);

        int s = upscaler.Scale;
        int ow = w * s, oh = h * s;
        float[] alpha;
        if (hasAlpha)
        {
            // Alpha : agrandissement bilinéaire puis « resserrage » des bords (courbe en S).
            // Les contours restent nets, pour un coût négligeable (le modèle ne traite que les couleurs).
            alpha = Resampler.ResizePlane(src.A, w, h, ow, oh, ResampleFilter.Bilinear, ct);
            for (int i = 0; i < alpha.Length; i++)
            {
                float x = Math.Clamp((alpha[i] - 0.2f) / 0.6f, 0f, 1f);
                alpha[i] = x * x * (3f - 2f * x);
            }
        }
        else
        {
            alpha = new float[ow * oh];
            Array.Fill(alpha, 1f);
        }
        return PlanarImage.FromStraight(ow, oh, up[0], up[1], up[2], alpha);
    }

    /// <summary>Rapport de progression synchrone (Progress&lt;T&gt; passerait par le fil de l'interface).</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
