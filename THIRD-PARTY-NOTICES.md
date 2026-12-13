# Composants tiers

| Composant | Utilisation | Licence | Source |
|---|---|---|---|
| .NET 10 (runtime, WPF) | Moteur de l'application, inclus dans l'installateur | MIT | https://github.com/dotnet |
| ONNX Runtime | Exécution locale des modèles d'IA | MIT | https://github.com/microsoft/onnxruntime |
| Silueta (modèle de détourage) | `models/segmentation.onnx` | Dérivé de U²-Net (Apache-2.0), publié par le projet rembg (MIT) | https://github.com/danielgatis/rembg — https://github.com/xuebinqin/U-2-Net |
| Real-ESRGAN « realesr-general-x4v3 » | `models/upscale-x4.onnx` (converti au format ONNX) | BSD-3-Clause, © 2021 Xintao Wang | https://github.com/xinntao/Real-ESRGAN |

Méthodes publiées reprises (réimplémentées, sans code tiers) : filtre guidé (He, Sun, Tang, 2010) ;
estimation rapide de la couleur de premier plan « blur fusion » (Forte, Pitié, 2021).

Les modèles d'IA ne sont pas stockés dans le dépôt : ils sont téléchargés depuis leurs sources officielles
par `scripts/prepare_models.py` lors de la construction. Avant toute redistribution commerciale,
vérifiez les licences sur ces pages.
