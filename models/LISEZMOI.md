# Modèles d'IA

Ce dossier reçoit les deux modèles utilisés par l'application. Ils ne sont pas stockés dans le dépôt
(trop lourds) : ils sont téléchargés et vérifiés automatiquement par :

```
python scripts/prepare_models.py
```

| Fichier | Rôle | Origine | Licence |
|---|---|---|---|
| `segmentation.onnx` | Suppression du fond | Silueta (U²-Net allégé), projet rembg | Apache-2.0 |
| `upscale-x4.onnx` | Amélioration de la qualité | Real-ESRGAN « general x4v3 », converti en ONNX | BSD-3-Clause |

Sans ces fichiers, l'application fonctionne quand même (fonds unis, redimensionnement), sans les fonctions d'IA.
