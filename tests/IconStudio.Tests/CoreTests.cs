using IconStudio.Core;
using IconStudio.Core.Ai;
using IconStudio.Core.Background;
using IconStudio.Core.Imaging;
using IconStudio.Core.Pipeline;

namespace IconStudio.Tests;

/// <summary>Faux modèle de détourage : renvoie un disque centré (simule une IA parfaite).</summary>
internal sealed class FakeDiscSegmenter(int size = 320, double radiusFraction = 0.3) : ISegmentationModel
{
    public int Calls;
    public int InputSize => size;
    public float[] Predict(float[] input, CancellationToken ct)
    {
        Calls++;
        Assert.Equal(3 * size * size, input.Length, "taille du tenseur d'entrée");
        var o = new float[size * size];
        double c = size / 2.0, r = size * radiusFraction;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                o[y * size + x] = Math.Sqrt((x + 0.5 - c) * (x + 0.5 - c) + (y + 0.5 - c) * (y + 0.5 - c)) < r ? 5f : -5f;
        return o;
    }
}

/// <summary>Faux modèle ×4 : agrandissement au plus proche voisin.</summary>
internal sealed class FakeNearestUpscaler : IUpscaleModel
{
    public int Calls;
    public int Scale => 4;
    public float[] Upscale(float[] input, int w, int h, CancellationToken ct)
    {
        Calls++;
        int ow = w * 4, oh = h * 4;
        var o = new float[3 * ow * oh];
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                    o[c * ow * oh + y * ow + x] = input[c * w * h + (y / 4) * w + x / 4];
        return o;
    }
}

public static class ImagingTests
{
    [Test]
    public static void Png_AllerRetour_RGBA_et_RGB()
    {
        var rng = new Random(42);
        var img = new RgbaImage(37, 23);
        rng.NextBytes(img.Pixels);
        byte[] png = PngEncoder.Encode(img);
        var back = Img.DecodePng(png);
        Assert.True(back.Pixels.AsSpan().SequenceEqual(img.Pixels), "pixels RGBA identiques après aller-retour");
        Assert.Equal((byte)6, png[25], "type couleur RGBA");

        var opaque = Img.Disc(64, (200, 10, 10), (255, 255, 255), 20);
        byte[] png2 = PngEncoder.Encode(opaque);
        Assert.Equal((byte)2, png2[25], "type couleur RGB pour une image opaque");
        Assert.True(Img.DecodePng(png2).Pixels.AsSpan().SequenceEqual(opaque.Pixels), "pixels RGB identiques");
    }

    [Test]
    public static void Couleur_Hex()
    {
        Assert.True(Rgb.TryParseHex("#5865F2", out var c) && c == new Rgb(0x58, 0x65, 0xF2), "#5865F2");
        Assert.True(Rgb.TryParseHex("fff", out c) && c == new Rgb(255, 255, 255), "forme courte");
        Assert.True(!Rgb.TryParseHex("#12345", out _), "longueur invalide refusée");
        Assert.True(!Rgb.TryParseHex("#GGGGGG", out _), "caractères invalides refusés");
        Assert.True(!Rgb.TryParseHex(null, out _), "null refusé");
    }

    [Test]
    public static void Redimension_ImageConstante_ResteConstante()
    {
        var plane = Enumerable.Repeat(0.7f, 50 * 30).ToArray();
        foreach (var f in new[] { ResampleFilter.Lanczos3, ResampleFilter.Bilinear, ResampleFilter.Box })
        {
            foreach (var (dw, dh) in new[] { (13, 7), (200, 90), (50, 30) })
            {
                float[] r = Resampler.ResizePlane(plane, 50, 30, dw, dh, f);
                Assert.Equal(dw * dh, r.Length, "taille");
                foreach (float v in r) Assert.Near(0.7, v, 1e-4, $"valeur constante ({f}, {dw}×{dh})");
            }
        }
    }

    [Test]
    public static void Redimension_Premultiplie_SansHaloDeCouleur()
    {
        // Moitié gauche rouge opaque, moitié droite transparente avec une couleur « parasite » verte.
        var img = new RgbaImage(40, 40);
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 40; x++)
            {
                int j = (y * 40 + x) * 4;
                if (x < 20) { img.Pixels[j] = 255; img.Pixels[j + 3] = 255; }
                else { img.Pixels[j + 1] = 255; img.Pixels[j + 3] = 0; }
            }
        var small = Resampler.Resize(PlanarImage.FromRgba(img), 15, 15).ToRgba();
        for (int i = 0; i < 15 * 15; i++)
        {
            byte a = small.Pixels[i * 4 + 3];
            if (a > 10) Assert.True(small.Pixels[i * 4 + 1] < 8, "aucune trace de vert dans les pixels visibles");
        }
    }

    [Test]
    public static void FlouBoite_IdentiqueAuCalculNaif()
    {
        var rng = new Random(1);
        int w = 31, h = 17, r = 3;
        var src = Enumerable.Range(0, w * h).Select(_ => (float)rng.NextDouble()).ToArray();
        float[] fast = Filters.BoxBlur(src, w, h, r);
        // Calcul naïf séparable avec bords répliqués.
        var tmp = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int k = -r; k <= r; k++) s += src[y * w + Math.Clamp(x + k, 0, w - 1)];
                tmp[y * w + x] = (float)(s / (2 * r + 1));
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int k = -r; k <= r; k++) s += tmp[Math.Clamp(y + k, 0, h - 1) * w + x];
                Assert.Near(s / (2 * r + 1), fast[y * w + x], 1e-4, $"pixel ({x},{y})");
            }
    }

    [Test]
    public static void FiltreGuide_ResteDansLesBornes()
    {
        var rng = new Random(3);
        int w = 64, h = 48;
        var guide = Enumerable.Range(0, w * h).Select(_ => (float)rng.NextDouble()).ToArray();
        var mask = Enumerable.Range(0, w * h).Select(i => i % w < 32 ? 1f : 0f).ToArray();
        float[] q = Filters.GuidedFilter(guide, mask, w, h, 4, 1e-3f);
        Assert.True(q.All(v => v >= 0f && v <= 1f), "valeurs dans [0,1]");
        Assert.True(q[10 * w + 2] > 0.8f && q[10 * w + 60] < 0.2f, "le masque garde sa forme");
    }

    [Test]
    public static void PixelArt_AgrandissementEntier()
    {
        var img = PlanarImage.FromRgba(Img.Solid(3, 2, 10, 20, 30));
        img.R[0] = 1f; // un pixel différent
        var big = Resampler.NearestInteger(img, 5);
        Assert.Equal(15, big.Width, "largeur");
        Assert.Equal(10, big.Height, "hauteur");
        Assert.Near(1.0, big.R[4 * 15 + 4], 1e-6, "le pixel (0,0) devient un bloc 5×5");
        Assert.True(big.R[4 * 15 + 5] < 0.1f, "le bloc voisin n'est pas contaminé");
    }
}

public static class BackgroundTests
{
    [Test]
    public static void FondUni_DisqueRougeSurBlanc()
    {
        var img = Img.Disc(200, (220, 20, 20), (255, 255, 255), 60);
        var border = SolidBackground.AnalyzeBorder(img);
        Assert.True(border.IsUniform, "bord uniforme détecté");
        Assert.Equal(new Rgb(255, 255, 255), border.Color, "couleur du fond");

        var cut = SolidBackground.Remove(img, border.Color, border.Tolerance, false);
        Assert.Equal((byte)255, Img.A(cut, 100, 100), "centre opaque");
        Assert.Equal((byte)0, Img.A(cut, 2, 2), "coin transparent");
        Assert.Equal((byte)0, Img.A(cut, 100, 30), "fond au-dessus du disque transparent");

        // Pixels de bord : aucune trace de blanc (G et B doivent rester proches de ceux du rouge).
        int edge = 0;
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 200; x++)
            {
                var (r, g, b, a) = Img.Px(cut, x, y);
                if (a is > 20 and < 235)
                {
                    edge++;
                    Assert.True(g < 70 && b < 70 && r > 150, $"bord décontaminé en ({x},{y}) : {r},{g},{b},{a}");
                }
            }
        Assert.True(edge > 50, "un anticrénelage progressif est conservé");
    }

    [Test]
    public static void FondUni_ZonesEnfermees()
    {
        // Anneau rouge : le trou central est blanc et n'est pas relié au bord.
        var ring = Img.Disc(200, (200, 0, 0), (255, 255, 255), 80, innerRadius: 40);
        var border = SolidBackground.AnalyzeBorder(ring);
        var kept = SolidBackground.Remove(ring, border.Color, border.Tolerance, removeEnclosed: false);
        Assert.Equal((byte)255, Img.A(kept, 100, 100), "trou central conservé par défaut");
        var removed = SolidBackground.Remove(ring, border.Color, border.Tolerance, removeEnclosed: true);
        Assert.Equal((byte)0, Img.A(removed, 100, 100), "trou central retiré sur demande");
        Assert.Equal((byte)255, Img.A(removed, 100, 40), "l'anneau reste opaque");
    }

    [Test]
    public static void FondUni_SujetClairSurFondClair_SansContourSombre()
    {
        // Disque gris clair sur blanc : le bord ne doit pas devenir foncé.
        var img = Img.Disc(160, (200, 200, 200), (255, 255, 255), 50);
        var border = SolidBackground.AnalyzeBorder(img);
        var cut = SolidBackground.Remove(img, border.Color, border.Tolerance, false);
        for (int i = 0; i < 160 * 160; i++)
        {
            byte a = cut.Pixels[i * 4 + 3];
            if (a > 60) Assert.True(cut.Pixels[i * 4] > 150, "pas de liseré sombre sur un sujet clair");
        }
        Assert.Equal((byte)255, Img.A(cut, 80, 80), "centre opaque");
    }

    [Test]
    public static void Bord_NonUniforme()
    {
        var img = new RgbaImage(100, 100);
        for (int y = 0; y < 100; y++)
            for (int x = 0; x < 100; x++)
            {
                int j = (y * 100 + x) * 4;
                img.Pixels[j] = (byte)(x * 2.5); img.Pixels[j + 1] = (byte)(y * 2.5); img.Pixels[j + 2] = 128; img.Pixels[j + 3] = 255;
            }
        Assert.True(!SolidBackground.AnalyzeBorder(img).IsUniform, "un dégradé n'est pas un fond uni");
    }

    [Test]
    public static void Nettoyage_PetitesIles()
    {
        int w = 50, h = 50;
        var a = new float[w * h];
        for (int y = 10; y < 40; y++) for (int x = 10; x < 40; x++) a[y * w + x] = 1f; // grand sujet
        a[2 * w + 2] = 1f; a[2 * w + 3] = 1f;                                          // poussière
        MaskCleanup.RemoveSmallIslands(a, w, h, 10);
        Assert.Equal(0f, a[2 * w + 2], "poussière retirée");
        Assert.Equal(1f, a[20 * w + 20], "sujet conservé");
    }
}

public static class AiTests
{
    [Test]
    public static void Tuiles_IdentiquesAuTraitementDirect()
    {
        int w = 250, h = 131;
        var rng = new Random(5);
        float[][] rgb = [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, w * h).Select(_ => (float)rng.NextDouble()).ToArray())];
        var model = new FakeNearestUpscaler();
        var tiled = new TiledUpscaler(model, tileSize: 64, overlap: 8).Upscale(rgb, w, h, null, CancellationToken.None);
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < h * 4; y++)
                for (int x = 0; x < w * 4; x++)
                    Assert.Near(rgb[c][(y / 4) * w + x / 4], tiled[c][y * w * 4 + x], 1e-6, "pixel recomposé");
        Assert.Equal(4 * 3, model.Calls, "nombre de tuiles (4 × 3)");
    }

    [Test]
    public static void Pretraitement_Normalisation()
    {
        var one = Enumerable.Repeat(1f, 16 * 16).ToArray();
        float[] input = AiBackgroundRemover.Preprocess(one, one, one, 16, 16, 8, CancellationToken.None);
        Assert.Equal(3 * 64, input.Length, "taille");
        Assert.Near((1 - 0.485) / 0.229, input[0], 1e-3, "canal R normalisé");
        Assert.Near((1 - 0.406) / 0.225, input[2 * 64], 1e-3, "canal B normalisé");
    }

    [Test]
    public static void DetourageIA_AvecFauxModele()
    {
        // Photo « bruitée » non uniforme : seul le faux modèle sait où est le sujet.
        var rng = new Random(9);
        var img = new RgbaImage(300, 300);
        rng.NextBytes(img.Pixels);
        for (int i = 3; i < img.Pixels.Length; i += 4) img.Pixels[i] = 255;
        var cut = new AiBackgroundRemover(new FakeDiscSegmenter()).Remove(img, CancellationToken.None);
        Assert.True(Img.A(cut, 150, 150) > 200, "centre conservé");
        Assert.True(Img.A(cut, 5, 5) < 20, "coin retiré");
    }
}

public static class PipelineTests
{
    private static IconProject Project(RgbaImage img, ISegmentationModel? seg = null, IUpscaleModel? up = null)
        => new(img, "test.png", new IconEngine(seg, up));

    [Test]
    public static void Auto_LogoSurFondBlanc_DonneUneIconeCentree()
    {
        var logo = Img.Disc(900, (30, 120, 220), (255, 255, 255), 200, cx: 300, cy: 500); // sujet décentré
        var project = Project(logo);
        var settings = new IconSettings { Preset = IconPresets.ServerIcon, MarginPercent = 10 };
        var result = project.Build(settings, null, CancellationToken.None);
        Assert.Equal(512, result.Image.Width, "largeur");
        Assert.Equal(512, result.Image.Height, "hauteur");
        Assert.True(result.Note.Contains("Fond uni"), "le mode automatique a choisi le fond uni");

        var b = IconProject.AlphaBounds(result.Image, 8);
        int margin = (int)Math.Round(512 * 0.10);
        Assert.True(b.X >= margin - 2 && b.Y >= margin - 2, $"marge respectée en haut/gauche ({b})");
        Assert.True(b.X + b.Width <= 512 - margin + 2 && b.Y + b.Height <= 512 - margin + 2, $"marge respectée en bas/droite ({b})");
        Assert.Near(256, b.X + b.Width / 2.0, 2, "centré horizontalement");
        Assert.Near(256, b.Y + b.Height / 2.0, 2, "centré verticalement");
        Assert.Equal((byte)0, Img.A(result.Image, 3, 3), "coins transparents");

        byte[] png = PngEncoder.Encode(result.Image);
        Assert.True(png.Length < IconPresets.ServerIcon.MaxBytes, "poids sous la limite Discord");
    }

    [Test]
    public static void TousLesFormats_TailleExacteEtPoidsAutorise()
    {
        var project = Project(Img.Disc(300, (250, 180, 0), (0, 0, 0), 120));
        foreach (var preset in IconPresets.All)
        {
            var r = project.Build(new IconSettings { Preset = preset }, null, CancellationToken.None);
            Assert.Equal(preset.Size, r.Image.Width, $"{preset.Id} largeur");
            Assert.Equal(preset.Size, r.Image.Height, $"{preset.Id} hauteur");
            Assert.True(PngEncoder.Encode(r.Image).Length <= preset.MaxBytes, $"{preset.Id} poids");
        }
    }

    [Test]
    public static void Auto_ImageDejaTransparente_EstConservee()
    {
        var img = Img.Solid(100, 100, 255, 0, 0, 0);
        for (int y = 30; y < 70; y++) for (int x = 30; x < 70; x++) img.Pixels[(y * 100 + x) * 4 + 3] = 255;
        var cut = Project(img).GetCutout(BackgroundMode.Auto, false, null, CancellationToken.None);
        Assert.Equal(BackgroundMode.Keep, cut.UsedMode, "mode utilisé");
        Assert.Equal(new PixelRect(30, 30, 40, 40), cut.Bounds, "zone utile");
    }

    [Test]
    public static void CouleurDeFond_RendLIconeOpaque()
    {
        var project = Project(Img.Disc(200, (255, 255, 255), (0, 0, 0), 70));
        Assert.True(Rgb.TryParseHex("#5865F2", out var fill), "couleur");
        var r = project.Build(new IconSettings { FillColor = fill, Preset = IconPresets.Emoji }, null, CancellationToken.None);
        Assert.True(r.Image.IsFullyOpaque(), "icône opaque");
        var corner = Img.Px(r.Image, 0, 0);
        Assert.Equal((0x58, 0x65, 0xF2), (corner.r, corner.g, corner.b), "coin de la couleur choisie");
    }

    [Test]
    public static void PixelArt_ResteNet()
    {
        var img = new RgbaImage(16, 16);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                int j = (y * 16 + x) * 4;
                bool dark = ((x / 2) + (y / 2)) % 2 == 0;
                img.Pixels[j] = dark ? (byte)20 : (byte)240; img.Pixels[j + 1] = 60; img.Pixels[j + 2] = 90; img.Pixels[j + 3] = 255;
            }
        var r = Project(img, up: new FakeNearestUpscaler()).Build(
            new IconSettings { PixelArt = true, Background = BackgroundMode.Keep, MarginPercent = 0 }, null, CancellationToken.None);
        var colors = new HashSet<int>();
        for (int i = 0; i < r.Image.Pixels.Length; i += 4)
            if (r.Image.Pixels[i + 3] > 0) colors.Add(r.Image.Pixels[i] << 16 | r.Image.Pixels[i + 1] << 8 | r.Image.Pixels[i + 2]);
        Assert.Equal(2, colors.Count, "seulement les 2 couleurs d'origine (aucun lissage)");
        Assert.True(!r.Upscaled, "pas d'IA en mode pixel art");
    }

    [Test]
    public static void Amelioration_UtiliseLIA_EtLeCache()
    {
        var up = new FakeNearestUpscaler();
        var project = Project(Img.Disc(120, (10, 200, 90), (255, 255, 255), 50), up: up);
        var s = new IconSettings { Preset = IconPresets.ServerIcon };
        var r1 = project.Build(s, null, CancellationToken.None);
        Assert.True(r1.Upscaled, "image petite : amélioration IA utilisée");
        int calls = up.Calls;
        Assert.True(calls > 0, "le modèle a été appelé");
        project.Build(s with { MarginPercent = 20 }, null, CancellationToken.None);
        project.Build(s with { Preset = IconPresets.Avatar }, null, CancellationToken.None);
        Assert.Equal(calls, up.Calls, "le changement de marge/format ne relance pas l'IA");
        project.Build(s with { Preset = IconPresets.Emoji }, null, CancellationToken.None);
        Assert.Equal(calls, up.Calls, "l'emoji réutilise aussi le résultat en cache");
        var role = project.Build(s with { Preset = IconPresets.RoleIcon }, null, CancellationToken.None);
        Assert.True(!role.Upscaled, "pas d'IA quand l'image est déjà assez grande");
    }

    [Test]
    public static void NombreDePasses()
    {
        Assert.Equal(0, IconProject.UpscalePasses(600, 471, 4), "déjà assez grande");
        Assert.Equal(0, IconProject.UpscalePasses(240, 471, 4), "agrandissement < ×2 : pas d'IA");
        Assert.Equal(1, IconProject.UpscalePasses(200, 471, 4), "une passe");
        Assert.Equal(2, IconProject.UpscalePasses(64, 471, 4), "deux passes pour une très petite image");
        Assert.Equal(1, IconProject.UpscalePasses(100, 400, 4), "une passe suffit (×4)");
    }

    [Test]
    public static void ModeIA_SansModele_MessageClair()
    {
        var ex = Assert.Throws<IconStudioException>(
            () => Project(Img.Solid(50, 50, 1, 2, 3)).GetCutout(BackgroundMode.Ai, false, null, CancellationToken.None),
            "mode IA sans modèle");
        Assert.True(ex.Message.Contains("IA"), "message en français qui parle de l'IA");
    }

    [Test]
    public static void Auto_AvecIA_QuandLeFondNestPasUni()
    {
        var rng = new Random(2);
        var photo = new RgbaImage(240, 240);
        rng.NextBytes(photo.Pixels);
        for (int i = 3; i < photo.Pixels.Length; i += 4) photo.Pixels[i] = 255;
        var seg = new FakeDiscSegmenter();
        var project = Project(photo, seg);
        var r = project.Build(new IconSettings(), null, CancellationToken.None);
        Assert.True(r.Note.Contains("IA"), "le mode automatique a choisi l'IA");
        project.Build(new IconSettings { MarginPercent = 25 }, null, CancellationToken.None);
        Assert.Equal(1, seg.Calls, "le détourage est mis en cache");
    }

    [Test]
    public static void ImageUnie_NePlantePas()
    {
        var r = Project(Img.Solid(64, 64, 255, 255, 255)).Build(new IconSettings(), null, CancellationToken.None);
        Assert.Equal(512, r.Image.Width, "icône produite");
    }

    [Test]
    public static void Annulation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var project = Project(Img.Disc(300, (1, 2, 3), (255, 255, 255), 100));
        Assert.Throws<OperationCanceledException>(
            () => project.Build(new IconSettings(), null, cts.Token), "annulation respectée");
    }

    [Test]
    public static void ImageTresAllongee()
    {
        var thin = Img.Solid(1000, 3, 200, 0, 0);
        var r = Project(thin).Build(new IconSettings { Background = BackgroundMode.Keep, Preset = IconPresets.RoleIcon }, null, CancellationToken.None);
        Assert.Equal(64, r.Image.Width, "largeur");
        Assert.True(IconProject.AlphaBounds(r.Image, 8).Height >= 1, "au moins une ligne visible");
    }
}

public static class FileTests
{
    [Test]
    public static void NomsDeFichiers()
    {
        Assert.Equal("Mon Logo final", FileNaming.SanitizeBaseName("Mon Logo!!.final.PNG"), "caractères spéciaux");
        Assert.Equal("Équipe été", FileNaming.SanitizeBaseName(@"C:\Users\x\Équipe été.jpg"), "accents conservés");
        Assert.Equal("image", FileNaming.SanitizeBaseName("???.png"), "nom vide");
        Assert.Equal("_CON", FileNaming.SanitizeBaseName("CON.png"), "nom réservé Windows");
        Assert.Equal("logo_emoji.png", FileNaming.BuildFileName("logo.webp", IconPresets.Emoji), "nom final");
        Assert.True(FileNaming.SanitizeBaseName(new string('a', 200) + ".png").Length <= 40, "longueur limitée");
    }

    [Test]
    public static void CheminUnique()
    {
        var existing = new HashSet<string> { Path.Combine("d", "a.png"), Path.Combine("d", "a (2).png") };
        Assert.Equal(Path.Combine("d", "a (3).png"), FileNaming.GetUniquePath("d", "a.png", existing.Contains), "suffixe (3)");
        Assert.Equal(Path.Combine("d", "b.png"), FileNaming.GetUniquePath("d", "b.png", existing.Contains), "nom libre");
    }

    [Test]
    public static void EcritureAtomique_SansEcraser()
    {
        string dir = Path.Combine(Path.GetTempPath(), "iconstudio-tests-" + Guid.NewGuid().ToString("N"), "dossier avec espaces é");
        try
        {
            string p1 = FileNaming.WriteNewFileAtomically(dir, "icône.png", [1, 2, 3]);
            string p2 = FileNaming.WriteNewFileAtomically(dir, "icône.png", [4, 5]);
            Assert.True(p1 != p2, "deux fichiers distincts");
            Assert.True(File.ReadAllBytes(p1).SequenceEqual(new byte[] { 1, 2, 3 }), "premier fichier intact");
            Assert.True(File.ReadAllBytes(p2).SequenceEqual(new byte[] { 4, 5 }), "second fichier écrit");
            Assert.Equal(2, Directory.GetFiles(dir).Length, "aucun fichier temporaire restant");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, true);
        }
    }
}
