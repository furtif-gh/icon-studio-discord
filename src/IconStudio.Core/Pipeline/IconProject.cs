using IconStudio.Core.Ai;
using IconStudio.Core.Background;
using IconStudio.Core.Imaging;

namespace IconStudio.Core.Pipeline;

/// <summary>Modèles d'IA disponibles (chacun est facultatif : l'application fonctionne sans).</summary>
public sealed class IconEngine(ISegmentationModel? segmenter, IUpscaleModel? upscaler)
{
    public ISegmentationModel? Segmenter { get; } = segmenter;
    public IUpscaleModel? Upscaler { get; } = upscaler;
    public bool CanSegment => Segmenter is not null;
    public bool CanUpscale => Upscaler is not null;
}

/// <summary>Image détourée, avec la zone utile.</summary>
public sealed record CutoutResult(RgbaImage Image, PixelRect Bounds, BackgroundMode UsedMode, string Note);

/// <summary>Icône produite et explication de ce qui a été fait.</summary>
public sealed record IconResult(RgbaImage Image, string Note, bool Upscaled);

/// <summary>
/// Une image importée et ses calculs intermédiaires mis en cache :
/// le détourage (coûteux) n'est fait qu'une fois par mode, l'amélioration IA une fois par besoin,
/// et le rendu final (marge, format, couleur) est quasi instantané.
/// Les méthodes peuvent être appelées depuis n'importe quel thread.
/// </summary>
public sealed class IconProject
{
    private readonly IconEngine _engine;
    private readonly object _lock = new();
    private readonly Dictionary<(BackgroundMode, bool), CutoutResult> _cutouts = [];
    private readonly Dictionary<(BackgroundMode, bool, int), PlanarImage> _contents = [];

    public RgbaImage Source { get; }
    public string SourceName { get; }

    public IconProject(RgbaImage source, string sourceName, IconEngine engine)
    {
        Source = source;
        SourceName = sourceName;
        _engine = engine;
    }

    /// <summary>Chaîne complète : détourage → amélioration → rendu.</summary>
    public IconResult Build(IconSettings settings, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        CutoutResult cut = GetCutout(settings.Background, settings.RemoveEnclosed, progress, ct);
        (PlanarImage content, bool upscaled) = GetContent(cut, settings, progress, ct);
        progress?.Report(new ProgressInfo("Finalisation…"));
        RgbaImage image = Render(content, settings, upscaled, ct);
        string note = cut.Note + (upscaled ? " Qualité améliorée par l'IA." : "");
        return new IconResult(image, note, upscaled);
    }

    // ---------------------------------------------------------------- Détourage

    public CutoutResult GetCutout(BackgroundMode mode, bool removeEnclosed, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var key = (mode, removeEnclosed && mode is BackgroundMode.Auto or BackgroundMode.SolidColor);
        lock (_lock)
        {
            if (_cutouts.TryGetValue(key, out var cached)) return cached;
        }
        CutoutResult result = ComputeCutout(mode, key.Item2, progress, ct);
        lock (_lock)
        {
            _cutouts[key] = result;
        }
        return result;
    }

    private CutoutResult ComputeCutout(BackgroundMode mode, bool removeEnclosed, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        switch (mode)
        {
            case BackgroundMode.Keep:
                return Finish(Source, BackgroundMode.Keep, "Fond conservé.");

            case BackgroundMode.SolidColor:
            {
                progress?.Report(new ProgressInfo("Suppression du fond uni…"));
                BorderAnalysis border = SolidBackground.AnalyzeBorder(Source);
                float tolerance = border.IsUniform ? border.Tolerance : Math.Max(border.Tolerance, 40f);
                RgbaImage img = SolidBackground.Remove(Source, border.Color, tolerance, removeEnclosed, ct);
                string note = border.IsUniform
                    ? $"Fond uni ({border.Color}) supprimé."
                    : "Le bord de l'image n'est pas d'une couleur unie : résultat approximatif. Essayez le mode IA.";
                return Finish(img, BackgroundMode.SolidColor, note);
            }

            case BackgroundMode.Ai:
                if (_engine.Segmenter is null)
                    throw new IconStudioException("Le module d'IA de détourage est introuvable. Réinstallez l'application ou choisissez « Couleur unie ».");
                return Finish(RunAi(progress, ct), BackgroundMode.Ai, "Fond supprimé par l'IA.");

            default: // Auto
            {
                if (Source.HasTransparency())
                    return Finish(Source, BackgroundMode.Keep, "L'image est déjà transparente : fond d'origine conservé.");

                BorderAnalysis border = SolidBackground.AnalyzeBorder(Source);
                if (border.IsUniform)
                {
                    progress?.Report(new ProgressInfo("Suppression du fond uni…"));
                    RgbaImage img = SolidBackground.Remove(Source, border.Color, border.Tolerance, removeEnclosed, ct);
                    // Si presque tout a disparu, ce n'était pas vraiment un « fond uni » : on passe à l'IA.
                    if (VisibleFraction(img) >= 0.002)
                        return Finish(img, BackgroundMode.SolidColor, $"Fond uni ({border.Color}) détecté et supprimé.");
                }
                if (_engine.Segmenter is not null)
                    return Finish(RunAi(progress, ct), BackgroundMode.Ai, "Fond supprimé par l'IA.");
                return Finish(Source, BackgroundMode.Keep, "Fond conservé (module d'IA absent).");
            }
        }
    }

    private RgbaImage RunAi(IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        progress?.Report(new ProgressInfo("Suppression du fond par l'IA…"));
        return new AiBackgroundRemover(_engine.Segmenter!).Remove(Source, ct);
    }

    private static CutoutResult Finish(RgbaImage img, BackgroundMode used, string note)
    {
        PixelRect bounds = AlphaBounds(img, 8);
        if (bounds.IsEmpty)
            throw new IconStudioException("Il ne reste rien de visible après la suppression du fond. Essayez un autre mode de fond (par exemple « Conserver le fond »).");
        return new CutoutResult(img, bounds, used, note);
    }

    private static double VisibleFraction(RgbaImage img)
    {
        long visible = 0;
        byte[] p = img.Pixels;
        for (int i = 3; i < p.Length; i += 4) if (p[i] >= 8) visible++;
        return visible / (double)(img.Width * img.Height);
    }

    /// <summary>Plus petit rectangle contenant tous les pixels d'alpha ≥ seuil.</summary>
    public static PixelRect AlphaBounds(RgbaImage img, byte threshold)
    {
        int w = img.Width, h = img.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        byte[] p = img.Pixels;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (p[row + x * 4 + 3] < threshold) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                maxY = y;
            }
        }
        return maxX < 0 ? new PixelRect(0, 0, 0, 0) : new PixelRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    // ---------------------------------------------------------------- Amélioration

    /// <summary>Côté maximal de l'image donnée à la 2e passe d'IA (borne le temps de calcul et la mémoire).</summary>
    private const int SecondPassMaxSide = 256;

    /// <summary>
    /// Nombre de passes d'IA ×4 utiles pour atteindre <paramref name="needed"/> pixels.
    /// En dessous d'un agrandissement ×2, le redimensionnement classique + netteté suffit (et coûte 1000 fois moins).
    /// </summary>
    public static int UpscalePasses(int side, int needed, int scale)
    {
        if (side * 2 >= needed) return 0;
        if (side * scale >= needed || side > 128) return 1;
        return 2;
    }

    private (PlanarImage content, bool upscaled) GetContent(CutoutResult cut, IconSettings s, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        int side = Math.Max(cut.Bounds.Width, cut.Bounds.Height);
        int passes = s.Enhance && !s.PixelArt && _engine.Upscaler is not null
            ? UpscalePasses(side, s.InnerSize, _engine.Upscaler.Scale)
            : 0;
        PlanarImage content = PlanarImage.FromRgba(cut.Image.Crop(cut.Bounds)); // découpe avant conversion : 4× moins de mémoire
        if (passes == 0) return (content, false);

        bool enclosed = s.RemoveEnclosed && s.Background is BackgroundMode.Auto or BackgroundMode.SolidColor;
        var upscaler = new TiledUpscaler(_engine.Upscaler!);
        // Chaque passe est mise en cache : changer la marge ou le format réutilise le travail déjà fait.
        for (int pass = 1; pass <= passes; pass++)
        {
            var key = (s.Background, enclosed, pass);
            lock (_lock)
            {
                if (_contents.TryGetValue(key, out var cached)) { content = cached; continue; }
            }
            if (pass >= 2 && Math.Max(content.Width, content.Height) > SecondPassMaxSide)
            {
                double k = SecondPassMaxSide / (double)Math.Max(content.Width, content.Height);
                content = Resampler.Resize(content, Math.Max(1, (int)Math.Round(content.Width * k)),
                    Math.Max(1, (int)Math.Round(content.Height * k)), ResampleFilter.Lanczos3, ct);
            }
            string label = passes > 1 ? $"Amélioration de la qualité par l'IA ({pass}/{passes})…" : "Amélioration de la qualité par l'IA…";
            content = Enhancer.UpscalePass(content, upscaler, label, progress, ct);
            lock (_lock)
            {
                _contents[key] = content;
            }
        }
        return (content, true);
    }

    // ---------------------------------------------------------------- Rendu final

    public static RgbaImage Render(PlanarImage content, IconSettings s, bool alreadyUpscaled, CancellationToken ct)
    {
        int size = s.Preset.Size;
        int inner = Math.Min(size, s.InnerSize);
        int cw = content.Width, ch = content.Height;
        int side = Math.Max(cw, ch);

        PlanarImage scaled;
        if (s.PixelArt)
        {
            int factor = inner / side;
            if (factor >= 1)
                scaled = Resampler.NearestInteger(content, factor);
            else
                scaled = Resampler.Resize(content, Fit(cw, side, inner), Fit(ch, side, inner), ResampleFilter.Box, ct);
        }
        else
        {
            int dw = Fit(cw, side, inner), dh = Fit(ch, side, inner);
            bool downscaling = dw < cw;
            scaled = Resampler.Resize(content, dw, dh, ResampleFilter.Lanczos3, ct);
            if (s.Enhance)
                Filters.Sharpen(scaled, downscaling && !alreadyUpscaled ? 0.35f : 0.15f, ct);
        }

        // Placement centré sur la toile carrée.
        var canvas = new PlanarImage(size, size);
        int ox = (size - scaled.Width) / 2, oy = (size - scaled.Height) / 2;
        for (int y = 0; y < scaled.Height; y++)
        {
            int s0 = y * scaled.Width, d0 = (oy + y) * size + ox;
            Array.Copy(scaled.R, s0, canvas.R, d0, scaled.Width);
            Array.Copy(scaled.G, s0, canvas.G, d0, scaled.Width);
            Array.Copy(scaled.B, s0, canvas.B, d0, scaled.Width);
            Array.Copy(scaled.A, s0, canvas.A, d0, scaled.Width);
        }

        if (s.FillColor is Rgb fill)
        {
            float fr = fill.R / 255f, fg = fill.G / 255f, fb = fill.B / 255f;
            for (int i = 0; i < canvas.PixelCount; i++)
            {
                float k = 1f - canvas.A[i];
                canvas.R[i] += fr * k;
                canvas.G[i] += fg * k;
                canvas.B[i] += fb * k;
                canvas.A[i] = 1f;
            }
        }
        return canvas.ToRgba();
    }

    private static int Fit(int length, int side, int inner)
        => Math.Clamp((int)Math.Round(length * (double)inner / side), 1, inner);
}
