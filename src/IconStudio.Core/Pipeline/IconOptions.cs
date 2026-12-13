using IconStudio.Core.Imaging;

namespace IconStudio.Core.Pipeline;

/// <summary>Format de sortie Discord.</summary>
/// <param name="Id">Identifiant stable (sauvegardé dans les réglages).</param>
/// <param name="Label">Libellé affiché.</param>
/// <param name="Size">Côté de l'image carrée, en pixels.</param>
/// <param name="MaxBytes">Poids maximal accepté par Discord.</param>
/// <param name="Round">Vrai si Discord l'affiche dans un cercle.</param>
/// <param name="FileSuffix">Suffixe ajouté au nom du fichier.</param>
public sealed record IconPreset(string Id, string Label, int Size, long MaxBytes, bool Round, string FileSuffix)
{
    public override string ToString() => Label;
}

public static class IconPresets
{
    public static IconPreset ServerIcon { get; } = new("server", "Icône de serveur (512 × 512)", 512, 10L * 1024 * 1024, true, "icone-serveur");
    public static IconPreset Avatar { get; } = new("avatar", "Photo de profil (512 × 512)", 512, 10L * 1024 * 1024, true, "photo-profil");
    public static IconPreset Emoji { get; } = new("emoji", "Emoji (128 × 128)", 128, 256 * 1024, false, "emoji");
    public static IconPreset Sticker { get; } = new("sticker", "Sticker (320 × 320)", 320, 512 * 1024, false, "sticker");
    public static IconPreset RoleIcon { get; } = new("role", "Icône de rôle (64 × 64)", 64, 256 * 1024, false, "icone-role");

    public static IReadOnlyList<IconPreset> All { get; } = [ServerIcon, Avatar, Emoji, Sticker, RoleIcon];

    public static IconPreset FromId(string? id) => All.FirstOrDefault(p => p.Id == id) ?? ServerIcon;

    /// <summary>Plus grande taille de sortie : sert à décider si l'amélioration IA est utile.</summary>
    public static int MaxSize { get; } = All.Max(p => p.Size);
}

public enum BackgroundMode
{
    /// <summary>Choix automatique : transparence existante, fond uni, sinon IA.</summary>
    Auto,
    /// <summary>Détourage par IA (photos, personnages, captures de jeu).</summary>
    Ai,
    /// <summary>Retrait d'un fond de couleur unie (logos, dessins).</summary>
    SolidColor,
    /// <summary>Aucun détourage : l'image est gardée telle quelle.</summary>
    Keep,
}

/// <summary>Réglages d'une icône.</summary>
public sealed record IconSettings
{
    public IconPreset Preset { get; init; } = IconPresets.ServerIcon;
    public BackgroundMode Background { get; init; } = BackgroundMode.Auto;
    /// <summary>Retirer aussi le fond enfermé dans les formes (mode couleur unie).</summary>
    public bool RemoveEnclosed { get; init; }
    /// <summary>Amélioration de la qualité (IA d'agrandissement + netteté).</summary>
    public bool Enhance { get; init; } = true;
    /// <summary>Pixel art : agrandissement en pixels nets, sans lissage.</summary>
    public bool PixelArt { get; init; }
    /// <summary>Marge autour du sujet, en % du côté (0 à 30).</summary>
    public int MarginPercent { get; init; } = 8;
    /// <summary>Couleur de fond de l'icône ; null = transparent.</summary>
    public Rgb? FillColor { get; init; }

    /// <summary>Côté disponible pour le sujet une fois la marge retirée.</summary>
    public int InnerSize
    {
        get
        {
            int margin = Math.Clamp(MarginPercent, 0, 30);
            return Math.Max(1, (int)Math.Round(Preset.Size * (1.0 - 2.0 * margin / 100.0)));
        }
    }
}

/// <summary>Étape en cours, pour la barre de progression.</summary>
public readonly record struct ProgressInfo(string Message, double? Fraction = null);
