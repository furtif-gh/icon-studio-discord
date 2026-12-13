namespace IconStudio.Core.Ai;

/// <summary>
/// Modèle de segmentation (détourage). L'implémentation ne fait QUE l'inférence :
/// tout le pré/post-traitement est dans le cœur, pour être testable sans IA.
/// </summary>
public interface ISegmentationModel
{
    /// <summary>Côté de l'image attendue par le modèle (ex. 320).</summary>
    int InputSize { get; }

    /// <summary>
    /// Entrée : tenseur NCHW [1, 3, InputSize, InputSize] déjà normalisé.
    /// Sortie : carte de saillance brute de InputSize × InputSize valeurs.
    /// </summary>
    float[] Predict(float[] input, CancellationToken ct);
}

/// <summary>Modèle de super-résolution (agrandissement ×Scale).</summary>
public interface IUpscaleModel
{
    int Scale { get; }

    /// <summary>
    /// Entrée : tenseur NCHW [1, 3, height, width], valeurs 0..1.
    /// Sortie : tenseur [1, 3, height×Scale, width×Scale].
    /// </summary>
    float[] Upscale(float[] input, int width, int height, CancellationToken ct);
}
