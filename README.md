# Kadr v0.1 — capture d'écran style Lightshot, en mieux

Première version Windows de Kadr. On appuie sur une touche, on trace la zone, on annote directement sur l'écran figé, puis Entrée : l'image est dans le presse-papiers.

## Installer Kadr

Lancez `dist\Kadr-Setup-0.1.0.exe`. Il suffit de Windows 10 (version 2004 ou plus récente) ou de Windows 11 : l'installateur embarque tout ce qu'il faut, rien d'autre n'est à télécharger.

L'assistant demande :

- **où installer Kadr.** Par défaut, dans `%LOCALAPPDATA%\Programs\Kadr`, pour vous seul et sans droits administrateur. Un dossier protégé comme Program Files installe Kadr pour tous les utilisateurs : Windows demande alors les droits administrateur, et seulement pour la copie des fichiers.
- **s'il faut faire de Kadr l'appli de capture par défaut.** La touche Impr. écran ouvre alors Kadr au lieu de l'Outil Capture de Windows, et Kadr se lance au démarrage. Si ShareX, Lightshot ou une autre appli de capture est ouverte, l'assistant le signale.
- **s'il faut lancer Kadr au démarrage de Windows** et ajouter un raccourci sur le Bureau. Le raccourci du menu Démarrer est toujours créé.

Kadr apparaît ensuite dans Paramètres > Applications, d'où on le désinstalle. La désinstallation ne retire que les fichiers que l'installation a posés, remet le réglage Impr. écran de Windows comme avant, et laisse vos captures dans `Images\Kadr`. Une case permet de supprimer aussi les réglages.

Relancer l'installateur met Kadr à jour au même endroit : il ferme Kadr proprement, garde vos choix et vos réglages, et retire les fichiers devenus inutiles.

Pour un déploiement sans fenêtre :

```powershell
.\Kadr-Setup-0.1.0.exe --quiet --launch
```

Options : `--dir "D:\Outils\Kadr"`, `--no-default`, `--no-startup`, `--desktop`. Le journal de l'installation est dans `%TEMP%\Kadr-Setup.log`.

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

Kadr s'installe dans la zone de notification (icône viseur bleue). Un clic gauche sur l'icône lance une capture, un clic droit ouvre le menu : historique, dossier des captures, lancement au démarrage de Windows, quitter.

Si une autre appli (ShareX, Lightshot, Greenshot…) garde déjà Impr. écran, Kadr le signale, propose Ctrl+Alt+K en attendant, et reprend la touche tout seul dès qu'elle est libérée.

## Raccourcis

| Raccourci | Effet |
| --- | --- |
| Impr. écran (ou Ctrl+Alt+K) | Capture de zone |
| Ctrl+Impr. écran | Recapture la dernière zone |
| Maj+Impr. écran | Écran entier (celui sous la souris) |
| Clic sans glisser | Capture la fenêtre survolée |
| Maj / Alt pendant le tracé | Carré ou ratio / tracé depuis le centre |
| Flèches (Maj : ×10) | Déplace la zone au pixel près |
| Ctrl+A | Sélectionne tout l'écran |
| C (avant le tracé) | Copie la couleur sous le curseur |
| V P L A R E H T N B | Déplacer, crayon, ligne, flèche, rectangle, ellipse, surligneur, texte, numéro, flou |
| Entrée ou Ctrl+C | Copier et fermer |
| Ctrl+S | Enregistrer sous… |
| Ctrl+T | Copier le texte de l'image (OCR local) |
| Ctrl+P | Épingler la capture au-dessus des fenêtres |
| Ctrl+Z / Ctrl+Y | Annuler / rétablir |
| Échap | Fermer |

Pendant un tracé, Maj donne un carré, une ligne droite à 45° ou un trait de surligneur bien droit. Sur une capture épinglée : glisser pour déplacer, molette pour zoomer, Ctrl+molette pour l'opacité, double-clic ou Échap pour fermer.

## Ce que fait la v0.1

- Capture figée de tous les écrans d'un coup, y compris avec des échelles d'affichage différentes (rendu au pixel près).
- Loupe ×8 avec coordonnées et couleur, réticule, taille en direct, détection des fenêtres au survol.
- Zone ajustable : 8 poignées, déplacement à la souris ou au clavier.
- Annotation sur place : crayon, ligne, flèche, rectangle, ellipse, surligneur, texte avec contour lisible, étapes numérotées, flou par pixellisation. Palette de 8 couleurs et 3 épaisseurs.
- Actions : copier (bitmap + PNG), enregistrer en PNG ou JPEG, OCR local avec le moteur de Windows, épingler.
- Historique dans `Images\Kadr`, avec le texte de chaque capture indexé en arrière-plan : on retrouve une capture en tapant un mot qu'elle contient.
- Rien n'est envoyé sur Internet.

## Mesures sur le PC de développement

Deux écrans (2560×1440 + 1920×1080, soit 4480×1440 px).

| Mesure | Résultat |
| --- | --- |
| Raccourci → overlay affiché | 77 à 131 ms (objectif : moins de 150 ms) |
| dont capture des pixels | 40 à 85 ms |
| Export d'une zone annotée 1100×640 | 15 ms |
| OCR de cette zone | 86 ms (moteur chaud) |

Kadr écrit ses mesures de latence dans `%LOCALAPPDATA%\Kadr\kadr.log` à chaque capture.

## Tests

```powershell
.\bin\Release\net10.0-windows10.0.19041.0\Kadr.exe --selftest C:\chemin\vers\dossier
```

L'autotest chronomètre une vraie capture puis la jette. Tout le reste se fait sur un bureau de démonstration synthétique : rendus de l'overlay en PNG, export, OCR, floutage, historique et recherche, écran à 125 %. Il écrit `rapport.txt` dans le dossier et ne touche ni à vos images ni à vos réglages. Code de sortie 0 = tout est OK.

`--latency-test fichier.txt` ouvre et referme 4 fois l'overlay sur le vrai écran et note les temps, sans rien enregistrer.

## Organisation du code

| Fichier | Rôle |
| --- | --- |
| `App.xaml.cs` | Démarrage, instance unique, raccourcis globaux, préchauffage |
| `ScreenCapture.cs` | Capture GDI du bureau virtuel, inventaire des écrans et fenêtres |
| `OverlayWindow.cs` | Fenêtre plein écran réutilisée, exécution des actions |
| `OverlayView.cs` | Sélection, souris, clavier, barres d'outils |
| `ChromeLayer.cs` | Assombrissement, cadre, poignées, loupe, aide |
| `Annotations.cs` | Formes, texte, numéros, pixellisation |
| `ImageActions.cs` | Export, presse-papiers, enregistrement, historique |
| `Ocr.cs` | OCR local (Windows.Media.Ocr) |
| `HistoryWindow.xaml` | Historique avec recherche dans le texte |
| `PinWindow.cs`, `Toast.cs`, `TrayIcon.cs` | Épingles, notifications, zone de notification |
| `SelfTest.cs` | Autotest hors écran |
| `kadr.ico`, `tools\make-icon.ps1` | Icône de l'appli et son générateur |
| `build-installer.ps1` | Fabrique `dist\Kadr-Setup-<version>.exe` et lance son autotest |

L'installateur est un projet à part, dans `Setup\` (.NET Framework 4.8, présent d'office dans Windows) :

| Fichier | Rôle |
| --- | --- |
| `Setup\Engine.cs` | Installation, mise à jour, désinstallation, réglage Impr. écran |
| `Setup\MainWindow.xaml` | Assistant aux couleurs de Kadr |
| `Setup\Payload.cs` | Lecture du paquet collé à la fin de l'exe |
| `Setup\Native.cs` | Raccourcis, choix du dossier, cadre de fenêtre |
| `Setup\SelfTest.cs` | Autotest dans un bac à sable (dossiers et registre de test) |

`Kadr-Setup.exe --selftest dossier` installe, met à jour et désinstalle Kadr dans un bac à sable, vérifie que le Kadr installé démarre, puis enregistre les écrans de l'assistant en PNG. Il ne touche ni à votre installation, ni à vos réglages Windows, ni au Kadr ouvert.

## Pas encore dans la v0.1

Envoi en ligne et page de partage, capture avec défilement, vidéo et GIF, floutage automatique des données sensibles, recettes, réglages des raccourcis. L'installateur n'est pas encore signé : au premier lancement d'un exe téléchargé, Windows SmartScreen affiche « Windows a protégé votre ordinateur » (Informations complémentaires > Exécuter quand même). Tout cela est prévu dans la roadmap du dossier projet.
