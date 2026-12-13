# Icon Studio pour Discord

Transformez n'importe quelle image en icône Discord propre, en quelques secondes, sans connexion Internet.

- **Suppression du fond** automatique : fond uni (logos, dessins) ou détourage par IA (photos, personnages, captures de jeu).
- **Amélioration de la qualité** : les petites images sont agrandies par une IA de super-résolution, puis rendues plus nettes.
- **Tous les formats Discord** : icône de serveur (512 px), photo de profil (512 px), emoji (128 px, ≤ 256 Ko), sticker (320 px, ≤ 512 Ko), icône de rôle (64 px).
- **Téléchargement en un clic** dans votre dossier *Téléchargements* (ou tous les formats d'un coup).
- **Aperçu réel** : l'icône telle que Discord l'affichera (rond ou carré), en thème sombre et clair.
- **Sobre** : aucune télémétrie, aucun envoi de données, rien ne tourne en arrière-plan, pas de démarrage avec Windows.

---

## Installation (utilisateurs)

1. Ouvrez la page **Releases** du dépôt GitHub (colonne de droite).
2. Téléchargez `IconStudio-x.y.z-installation.exe` et lancez-le. Aucun droit administrateur n'est demandé.
   - Vous préférez ne rien installer ? Prenez `IconStudio-x.y.z-portable.zip`, décompressez-le où vous voulez et lancez `IconStudio.exe`.
3. **Avertissement Windows SmartScreen** : l'exécutable n'est pas signé numériquement (un certificat coûte plusieurs centaines d'euros par an).
   Windows peut afficher « Windows a protégé votre ordinateur ». Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**.
   Pour vérifier que le fichier n'a pas été modifié, comparez son empreinte avec le fichier `SHA256SUMS.txt` de la version.

**Mise à jour** : téléchargez et lancez le nouvel installateur ; vos réglages sont conservés.
**Désinstallation** : Paramètres Windows → Applications → « Icon Studio pour Discord » → Désinstaller (réglages et journal sont supprimés).

Configuration requise : Windows 10 (version 1809 ou plus récente) ou Windows 11, 64 bits. Aucune carte graphique nécessaire.

## Utilisation

1. **Ouvrez une image** : bouton « Ouvrir une image… » (Ctrl+O), glisser-déposer dans la fenêtre, ou copier-coller (Ctrl+V) depuis un navigateur ou une capture d'écran.
2. **Choisissez le format Discord** voulu. L'aperçu se met à jour tout seul.
3. Ajustez si besoin :
   - *Suppression du fond* : « Automatique » convient presque toujours. Forcez « IA » pour une photo, « Couleur unie » pour un logo.
   - *Retirer aussi le fond à l'intérieur des formes* : pour vider l'intérieur des lettres (O, A, D…).
   - *Pixel art* : pour les sprites, garde des pixels bien nets.
   - *Marge* : espace autour du sujet (Discord rogne les icônes de serveur en cercle : 8 à 12 % évite de couper les coins).
   - *Fond de l'icône* : transparent, ou une couleur (#RRGGBB).
4. **Télécharger l'icône** (Ctrl+S) : le fichier PNG est enregistré dans *Téléchargements*, par exemple `logo_icone-serveur.png`.
   Un fichier existant n'est jamais écrasé (`logo_icone-serveur (2).png`, etc.).

| Raccourci | Action |
|---|---|
| Ctrl+O | Ouvrir une image |
| Ctrl+V | Coller une image |
| Ctrl+S | Télécharger l'icône |

---

## Publier le projet sur GitHub (pas à pas)

1. Créez un compte sur <https://github.com> si nécessaire, puis **New repository** : nom `icon-studio-discord`, visibilité **Public**, sans README (il existe déjà).
2. Envoyez les fichiers, au choix :
   - **Sans ligne de commande** : sur la page du dépôt vide, « uploading an existing file », glissez **tout le contenu** du dossier (y compris le dossier caché `.github`), puis **Commit changes**.
     Si le glisser-déposer ignore `.github`, créez le fichier `.github/workflows/build.yml` via « Add file → Create new file » et collez-y son contenu.
   - **Avec Git** (dans le dossier du projet) :
     ```
     git init -b main
     git add .
     git commit -m "Icon Studio 1.0.0"
     git remote add origin https://github.com/VOTRE-COMPTE/icon-studio-discord.git
     git push -u origin main
     ```
3. Onglet **Actions** : la construction démarre seule (≈ 5 minutes). Une coche verte = tout est compilé et testé.
4. **Publier une version téléchargeable** : onglet **Releases → Draft a new release → Choose a tag**, tapez `v1.0.0`, « Create new tag », puis **Publish release**.
   La construction se relance (≈ 5 minutes) et ajoute automatiquement à la version l'installateur, la version portable et `SHA256SUMS.txt`.
   (Avec Git : `git tag v1.0.0` puis `git push origin v1.0.0` ; la version est alors créée automatiquement.)
5. Pour une mise à jour : modifiez le code, envoyez-le, puis publiez une nouvelle étiquette (`v1.0.1`, `v1.1.0`…) et complétez `CHANGELOG.md`.

---

## Pour les développeurs

### Commandes

| But | Commande |
|---|---|
| Préparer les modèles d'IA (une fois) | `pip install numpy onnx onnxruntime` puis `python scripts/prepare_models.py` |
| Lancer les tests | `dotnet run -c Release --project tests/IconStudio.Tests` |
| Lancer l'application (Windows) | `dotnet run --project src/IconStudio.App` |
| Construire la version distribuée | `dotnet publish src/IconStudio.App -c Release -r win-x64 -o publish` |
| Construire l'installateur | `iscc /DAppVersion=1.0.0 installer\IconStudio.iss` (Inno Setup 6) |

Prérequis : SDK .NET 10, Python 3.10+ (uniquement pour préparer les modèles), Inno Setup 6 (uniquement pour l'installateur).

### Architecture

```
src/
  IconStudio.Core/   Cœur métier, sans aucune dépendance, entièrement testé
    Imaging/         Image de travail prémultipliée, redimensionnement Lanczos, filtres, encodeur PNG
    Background/      Fond uni : analyse du bord, remplissage, alpha des bords, décontamination
    Ai/              Pré/post-traitement des modèles, découpage en tuiles (aucun appel à l'IA ici)
    Pipeline/        Formats Discord, réglages, chaîne complète avec cache, noms de fichiers
  IconStudio.Ai/     Exécution des modèles ONNX (chargement à la demande, libération après 2 min d'inactivité)
  IconStudio.App/    Interface WPF : fenêtre, ouverture des images (décodeurs Windows), réglages, journal
tests/IconStudio.Tests/  30 tests automatisés (sans framework externe)
scripts/prepare_models.py  Téléchargement vérifié + conversion du modèle d'amélioration (sans PyTorch)
installer/IconStudio.iss   Installateur Inno Setup (par utilisateur, sans droits administrateur)
.github/workflows/build.yml  Construction, tests et publication automatiques sur Windows
```

Chaîne de traitement d'une image :

1. **Décodage** par Windows (WIC), directement à taille réduite si la photo dépasse 1600 px, orientation EXIF corrigée.
2. **Détourage** (mis en cache par mode) :
   - *déjà transparente* → conservée ;
   - *bord uni* → remplissage depuis les bords, puis pour chaque pixel du contour un alpha calculé comme un mélange « couleur du sujet voisin + couleur du fond » (pas de liseré blanc) ;
   - *sinon* → IA Silueta (U²-Net) en 320 × 320, masque affiné par **filtre guidé** sur l'image d'origine, petites îles supprimées, couleurs de bord **décontaminées** (méthode « blur fusion »).
3. **Recadrage** sur le sujet, puis si l'agrandissement nécessaire dépasse ×2 : **IA Real-ESRGAN ×4** par tuiles de 192 px (mémoire constante), 1 ou 2 passes, résultat mis en cache.
4. **Rendu** (quasi instantané) : redimensionnement Lanczos en couleurs prémultipliées, netteté légère, centrage avec marge, couleur de fond éventuelle.
5. **Encodage PNG** maison (filtre adaptatif par ligne + Deflate maximal), contrôle du poids maximal Discord, écriture atomique.

### Choix technologique

| Critère | **C# / .NET 10 + WPF** (retenu) | Tauri 2 (Rust + webview) | Python + Qt |
|---|---|---|---|
| Interface Windows native, mise à l'échelle, thème sombre | Oui (thème Fluent intégré) | Via HTML/CSS | Oui |
| Mémoire au repos | Faible (~60–90 Mo, *estimé*) | Faible + WebView2 (~100 Mo) | Élevée (150 Mo+) |
| IA locale (ONNX Runtime) | Bibliothèque officielle | Bibliothèque communautaire | Officielle |
| Décodage d'images | Intégré à Windows (aucune dépendance) | Bibliothèque à ajouter | Bibliothèque à ajouter |
| Taille de l'installateur | ~70–90 Mo (*estimé*, .NET inclus + 48 Mo de modèles) | ~60 Mo | 200 Mo+ |
| Temps de développement / maintenance | Court, un seul langage | Deux langages | Court, mais distribution fragile |

**Ce qu'on perd** : l'application est réservée à Windows, et l'installateur embarque le moteur .NET (environ 30 Mo compressés) pour que l'utilisateur n'ait rien à installer.
Electron a été écarté (200–400 Mo de RAM au repos). Les traitements lourds n'utilisent que du code natif optimisé (ONNX Runtime) ou des algorithmes en temps linéaire.

### Budgets de performance

| Budget | Objectif | Résultat |
|---|---|---|
| Démarrage | < 1 s | Précompilation ReadyToRun, modèles chargés seulement à la première utilisation. *Non mesuré sur Windows.* |
| CPU au repos | ≈ 0 % | Aucune minuterie active, aucun sondage ; fils d'ONNX Runtime configurés sans attente active ; barre de progression arrêtée quand elle est masquée. *Vérifié par relecture.* |
| Mémoire au repos | < 100 Mo | Modèles déchargés après 2 min d'inactivité ; image de travail limitée à 1600 px ; ramasse-miettes « poste de travail ». *Non mesuré sur Windows.* |
| Réactivité | jamais figée | Tous les calculs hors du fil de l'interface, annulables, avec progression ; aperçu recalculé 150 ms après le dernier réglage. |
| Traitement « fond uni » | rapide | **Mesuré : 243 ms** pour une image 1600 × 1067 (détourage + rendu 512 px), pic mémoire du processus de test **114 Mo** (Linux, 2 cœurs). |
| Détourage IA / amélioration IA | quelques secondes | *Non mesuré* (environnement de construction sans accès aux modèles). Estimation : 0,3–1,5 s et 1–5 s sur un PC 4 cœurs. |
| Disque / réseau | minimal | Aucune écriture hors enregistrement, réglages (< 1 Ko) et journal (plafonné à 2 × 512 Ko). Aucun accès réseau. |

### Données et sécurité

- Rien n'est envoyé sur Internet, aucune télémétrie.
- Réglages : `%LOCALAPPDATA%\IconStudio\reglages.json` (écriture atomique). Journal : `%LOCALAPPDATA%\IconStudio\journal.log`.
- Les fichiers enregistrés ne remplacent jamais un fichier existant ; écriture dans un fichier temporaire puis renommage.
- Aucun droit administrateur, aucun service, aucune tâche planifiée.
- Le script de modèles vérifie l'empreinte du modèle de détourage et lit le fichier PyTorch avec un lecteur restreint qui ne peut exécuter aucun code.

### Limites connues

- Windows uniquement. Pas de version macOS/Linux.
- GIF animés : seule la première image est utilisée (pas d'icône animée).
- WebP, HEIC et AVIF nécessitent les extensions d'images Microsoft (présentes par défaut sur la plupart des Windows 10/11 récents pour WebP).
- Le détourage IA vise le sujet principal ; sur une image avec plusieurs sujets ou un fond très chargé, essayez un autre mode ou recadrez l'image avant.
- Le modèle d'amélioration n'a pas d'empreinte publiée par son auteur : il est téléchargé depuis la page officielle de Real-ESRGAN en HTTPS, lu sans exécution de code, puis sa conversion est vérifiée numériquement.
- Le thème Fluent de WPF est encore marqué « expérimental » par Microsoft (rendu visuel uniquement).
- L'exécutable n'est pas signé (avertissement SmartScreen, voir Installation).

## Licences

Code sous licence MIT (voir `LICENSE`). Composants tiers : voir `THIRD-PARTY-NOTICES.md`.
Ce projet n'est ni affilié ni approuvé par Discord Inc. « Discord » est une marque de Discord Inc.
