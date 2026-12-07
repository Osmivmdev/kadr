# Kadr v0.2 — capture d'écran style Lightshot, en mieux

On appuie sur une touche, on trace la zone, on annote directement sur l'écran figé, puis Entrée : l'image est dans le presse-papiers. Kadr ne se connecte jamais à Internet : captures, texte lu et réglages restent sur le PC.

## Nouveautés de la v0.2

- **Interface style Mac** : fenêtres à feux tricolores sur fond Mica (Windows 11), barres de l'écran de capture en verre dépoli, menu et notifications arrondis, Réglages façon macOS.
- **Thèmes** : clair, sombre ou comme Windows, et couleur d'accent au choix (8 couleurs, celle de Windows, ou un code hexadécimal).
- **Réglages** : depuis le menu de l'icône, l'écran de capture (bouton roue dentée ou Ctrl+,) ou l'installateur.
- **Raccourcis modifiables**, et Impr. écran qui passe devant ShareX, Lightshot ou l'Outil Capture même s'ils l'utilisent.
- **Masquage automatique** : e-mails, clés d'API, mots de passe, cartes bancaires et IBAN pixellisés avant la copie (touche M dans l'écran de capture).
- **Capture avec défilement** : Kadr fait défiler une page ou une conversation et assemble une seule image.
- **Vidéo MP4 et GIF** d'une zone de l'écran.
- **Recettes** : des actions enchaînées après la capture (masquer, embellir style Mac, copier, enregistrer, lire le texte, épingler).
- **Installateur** : met à jour Kadr au même endroit s'il est déjà installé, et propose de désinstaller les autres applis de capture.

## Installer Kadr

Lancez `dist\Kadr-Setup-0.2.0.exe`. Il suffit de Windows 10 (version 2004 ou plus récente) ou de Windows 11 : l'installateur embarque tout ce qu'il faut.

- **Première installation** : Introduction, Destination, Réglages (Impr. écran, démarrage, Bureau, apparence et accent), Autres applis si besoin, Installation.
- **Kadr déjà installé** : l'assistant le retrouve (entrée de Paramètres > Applications, dossier noté par la dernière installation, dossiers habituels, ou Kadr installé en train de tourner) et le **met à jour au même endroit** : pas de choix de dossier, jamais de seconde installation. Il affiche la version installée et la nouvelle, garde les réglages, et retire les fichiers devenus inutiles. « Personnaliser… » permet de revoir les réglages.
- **Autres applis de capture** (ShareX, Lightshot, Greenshot, Snagit, PicPick…) : l'assistant les liste et propose de les désinstaller une par une, interrupteur désactivé par défaut. Leur propre programme de désinstallation s'ouvre, puis l'assistant vérifie qu'elles ont disparu.
- **Impr. écran ouvre toujours Kadr** : l'Outil Capture de Windows perd la touche, et Kadr passe devant les autres applis grâce à un crochet clavier, même si elles l'ont réservée.

La désinstallation (Paramètres > Applications) ne retire que les fichiers posés par l'installation, remet le réglage Impr. écran de Windows comme avant, et laisse captures et vidéos.

Pour un déploiement sans fenêtre :

```powershell
.\Kadr-Setup-0.2.0.exe --quiet --launch
```

Options : `--dir "D:\Outils\Kadr"`, `--no-default`, `--no-startup`, `--desktop`. Une mise à jour silencieuse garde l'apparence choisie dans Kadr. Le journal de l'installation est dans `%TEMP%\Kadr-Setup.log`.

## Lancer Kadr depuis le code

Il faut le SDK .NET 10.

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows10.0.19041.0\Kadr.exe
```

Pour refaire l'installateur (il sort dans `dist\`) :

```powershell
powershell -ExecutionPolicy Bypass -File build-installer.ps1
```

## Raccourcis

Tous les raccourcis globaux se changent dans Réglages > Raccourcis.

| Raccourci (par défaut) | Effet |
| --- | --- |
| Impr. écran (ou Ctrl+Alt+K) | Capture de zone |
| Ctrl+Impr. écran | Recapture la dernière zone |
| Maj+Impr. écran | Écran entier (celui sous la souris) |
| Ctrl+Alt+S | Capture avec défilement |
| Ctrl+Alt+R / Ctrl+Alt+G | Enregistrer une vidéo / un GIF (de nouveau pour arrêter) |

Dans l'écran de capture :

| Touche | Effet |
| --- | --- |
| Clic sans glisser | Capture la fenêtre survolée |
| Maj / Alt pendant le tracé | Carré ou ratio / tracé depuis le centre |
| Flèches (Maj : ×10) | Déplace la zone au pixel près |
| V P L A R E H T N B | Déplacer, crayon, ligne, flèche, rectangle, ellipse, surligneur, texte, numéro, flou |
| M | Masquer les infos sensibles |
| 1 à 9 | Lancer une recette |
| Entrée ou Ctrl+C | Copier (ou la recette choisie pour Entrée) |
| Ctrl+S / Ctrl+T / Ctrl+P | Enregistrer sous… / copier le texte / épingler |
| Ctrl+D / Ctrl+R / Ctrl+G | Défilement / vidéo / GIF de la zone |
| Ctrl+, | Réglages |
| Ctrl+Z / Ctrl+Y | Annuler / rétablir |
| Échap | Fermer |

## Comment ça marche

- **Impr. écran prioritaire** : un crochet clavier bas niveau, sur son propre fil, voit la touche avant les raccourcis des autres applis. Il est reposé quand une appli de capture démarre (elle a pu poser le sien devant).
- **Masquage** : l'OCR de Windows lit l'image, puis des règles repèrent e-mails, clés (sk-…, ghp_…, AKIA…, préfixe_live_…), « mot de passe : … », cartes (clé de Luhn), IBAN (clé 97) et, en option, téléphones. Windows refuse de rendre une ligne qui contient un vrai numéro de carte : Kadr repère ces lignes de texte sautées et les relit par morceaux, en corrigeant les confusions O/0 et I/1.
- **Défilement** : la souris est placée au centre de la zone, Kadr envoie la molette, attend la fin du défilement doux, puis aligne chaque image sur la précédente (en-tête et pied fixes repérés, barre de défilement ignorée). Bouger la souris ou Échap arrête.
- **Vidéo** : encodeur H.264 de Windows (matériel quand il existe). **GIF** : encodeur maison, palette exacte pour les interfaces, seules les zones qui changent sont réécrites. Le cadre et la barre de contrôle n'apparaissent pas dans l'enregistrement.

## Mesures sur le PC de développement

Deux écrans (2560×1440 + 1920×1080, soit 4480×1440 px).

| Mesure | Résultat |
| --- | --- |
| Raccourci → écran de capture affiché (barres en verre comprises) | 79 à 144 ms (objectif : moins de 150 ms) |
| Masquage d'une zone 1100×640 (OCR et relecture compris) | 90 à 130 ms |
| Défilement réel d'une fenêtre de test | 37 images assemblées en 5,5 s, hauteur exacte |
| Vidéo MP4 640×360, 45 images | encodée en 0,6 s |
| Installateur | 72 Mo (Kadr autonome : 271 fichiers, 182 Mo installés) |

## Tests

```powershell
.\bin\Release\net10.0-windows10.0.19041.0\Kadr.exe --selftest C:\chemin\vers\dossier
```

L'autotest chronomètre une vraie capture puis la jette. Tout le reste se fait sur un bureau de démonstration : annotation, export, OCR, masquage (règles et vraie facture), recettes, assemblage du défilement au pixel près, GIF relu, MP4 relu (dimensions, durée, image à l'endroit), thèmes, raccourcis, réglages d'une v0.1, et les écrans en PNG. Il ne touche ni au presse-papiers, ni à vos images, ni à vos réglages.

Essais sur le vrai écran : `--latency-test fichier.txt` (ouverture de l'écran de capture), `--scroll-test dossier` (une fenêtre de test défile quelques secondes, la souris est déplacée puis remise), `--window-test dossier` (photographie les Réglages et une notification).

`Kadr-Setup.exe --selftest dossier` installe, met à jour (d'une 0.1.0, et sans entrée dans Paramètres > Applications), désinstalle et teste les applis concurrentes dans un bac à sable, vérifie que le Kadr installé réussit son propre autotest, puis enregistre les écrans de l'assistant.

## Organisation du code

| Fichier | Rôle |
| --- | --- |
| `App.xaml.cs` | Démarrage, instance unique, raccourcis, choix de l'installateur, réglages |
| `Settings.cs`, `Theme.cs` | Réglages enregistrés, thèmes et accent, cadre des fenêtres (Mica) |
| `HotkeyManager.cs` | Raccourcis globaux et crochet Impr. écran |
| `UiKit.cs`, `Glass.cs` | Fenêtre style Mac, contrôles des réglages, verre dépoli |
| `OverlayWindow.cs`, `OverlayView.cs`, `ChromeLayer.cs`, `Annotations.cs` | Écran de capture et annotation |
| `Redactor.cs`, `Ocr.cs` | Masquage des infos sensibles, OCR local |
| `Recipes.cs` | Recettes, copie, style Mac |
| `ScrollCapture.cs` | Défilement et assemblage |
| `Recorder.cs`, `GifWriter.cs` | Vidéo MP4 et GIF |
| `SettingsWindow.cs`, `HistoryWindow.xaml`, `ResultWindow.cs`, `TrayIcon.cs`, `Toast.cs`, `PinWindow.cs` | Fenêtres, menu, notifications |
| `SelfTest.cs`, `LiveTests.cs` | Autotests |
| `Setup\` | Installateur (.NET Framework 4.8) : `Engine.cs` (installation, mise à jour, applis concurrentes), `MainWindow.xaml` (assistant style Mac), `SetupTheme.cs`, `SelfTest.cs` |

## Pas encore dans la v0.2

Son dans les vidéos, défilement horizontal, signature de l'installateur (au premier lancement, Windows SmartScreen affiche « Windows a protégé votre ordinateur » : Informations complémentaires > Exécuter quand même).
