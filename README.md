<p align="center"><img src="docs/icone.png" width="96" alt="Icône de Kadr"></p>

<h1 align="center">Kadr</h1>

<p align="center"><b>Capture d'écran pour Windows, style Lightshot, en mieux.</b><br>
Impr. écran, on trace la zone, on annote sur l'écran figé, Entrée : c'est copié.</p>

<p align="center"><a href="../../releases/latest"><b>Télécharger l'installateur</b></a> · Windows 10 (2004+) et 11 · 100 % hors ligne</p>

![Annotation directement sur l'écran figé](docs/annotation.png)

Kadr ne se connecte jamais à Internet : captures, texte lu et réglages restent sur le PC.

## Fonctionnalités

- **Capture instantanée** : Impr. écran (ou Win+Maj+S) fige l'écran ; une barre propose zone, défilement, vidéo, GIF, écran entier et Réglages. Clic sans glisser : la fenêtre survolée.
- **Annotation sur place** : crayon, ligne, flèche, rectangle, ellipse, surligneur, texte, numéros, flou, **projecteur** (tout s'assombrit sauf la zone qui compte) et **loupe-bulle** (un détail agrandi trois fois dans une bulle reliée à sa place). Chaque élément se déplace à la souris, s'efface (Suppr) et s'annule (Ctrl+Z).
- **Couleurs libres** : pastilles, roue des couleurs, code hexadécimal, pipette (I) et dernières couleurs.
- **Masquage automatique des infos sensibles** : e-mails, téléphones, mots de passe, clés d'API, cartes bancaires, IBAN, n° de sécu, adresses IP… pixellisés avant la copie, au pixel près.
- **Capture avec défilement** : une page ou une conversation entière en une seule image.
- **Vidéo MP4 et GIF** d'une zone de l'écran, avec un **montage** à la fin : ne garder qu'un extrait (deux poignées, ou « 3 s · 5 s · 10 s »), **copier sans enregistrer**, enregistrer, ou supprimer. **Clics et raccourcis visibles** : un cercle à chaque clic, Ctrl+C ou Entrée affichés en touches en bas de l'image (jamais les lettres tapées seules).
- **Texte de l'image** (OCR local), **épingles** toujours au premier plan, **historique** des captures avec recherche dans le texte.
- **Recettes** : des actions enchaînées après la capture (masquer, embellir style Mac, copier, enregistrer, lire le texte, épingler).
- **Interface style macOS** : Mica, verre dépoli, thème clair ou sombre, couleur d'accent au choix ou celle de Windows.
- **Impr. écran et Win+Maj+S réservées à Kadr**, raccourcis modifiables. **Réglages sans faire de capture** : rouvrez Kadr depuis le menu Démarrer, ou Ctrl+Alt+P.
- **Écran de capture épuré** si on préfère : zone sans trait (seules ses poignées la marquent) et sans les grandes lignes qui suivent la souris (Réglages > Capture et vidéo).

| Montage d'un enregistrement | Masquage automatique |
| --- | --- |
| ![Garder un extrait, copier sans enregistrer ou supprimer](docs/montage.png) | ![Infos sensibles masquées dans une conversation](docs/masquage-messages.png) |

| Projecteur et loupe-bulle | Clics et raccourcis dans une vidéo |
| --- | --- |
| ![Le total éclairé, son montant agrandi dans une bulle](docs/projecteur-loupe.png) | ![Un clic et Ctrl+C dessinés dans l'enregistrement](docs/clics-touches.png) |

| Couleurs et pipette | Réglages |
| --- | --- |
| ![Roue des couleurs, code hexa et pipette](docs/couleurs.png) | ![Réglages de confidentialité](docs/reglages-confidentialite.png) |


L'historique des versions est dans [CHANGELOG.md](CHANGELOG.md).

## Installer Kadr

Téléchargez `Kadr-Setup-0.4.0.exe` (2 Mo) dans les [Releases](../../releases/latest) et lancez-le. Il faut Windows 10 (version 2004 ou plus récente) ou Windows 11.

Kadr s'appuie sur **.NET 10 Desktop Runtime**, le composant de Microsoft pour les applis Windows modernes. S'il manque, l'installateur le télécharge chez Microsoft (environ 60 Mo, une seule fois), vérifie que le fichier porte bien la signature de Microsoft, puis l'installe (Windows demande les droits administrateur). Kadr lui-même ne se connecte jamais à Internet.

- **Première installation** : Introduction, Destination, Réglages (Impr. écran, démarrage, Bureau, apparence et accent), Autres applis si besoin, Installation.
- **Kadr déjà installé** : l'assistant le retrouve (entrée de Paramètres > Applications, dossier noté par la dernière installation, dossiers habituels, ou Kadr installé en train de tourner) et le **met à jour au même endroit** : pas de choix de dossier, jamais de seconde installation. Il affiche la version installée et la nouvelle, garde les réglages, et retire les fichiers devenus inutiles. « Personnaliser… » permet de revoir les réglages.
- **Autres applis de capture** (ShareX, Lightshot, Greenshot, Snagit, PicPick…) : l'assistant les liste et propose de les désinstaller une par une, interrupteur désactivé par défaut. Leur propre programme de désinstallation s'ouvre, puis l'assistant vérifie qu'elles ont disparu.
- **Impr. écran et Win+Maj+S ouvrent toujours Kadr** : l'Outil Capture de Windows perd les deux touches, et Kadr passe devant les autres applis grâce à un crochet clavier, même si elles les ont réservées. Seules les fenêtres lancées en administrateur gardent ces touches.

La désinstallation (Paramètres > Applications) ne retire que les fichiers posés par l'installation, remet le réglage Impr. écran de Windows comme avant, et laisse captures et vidéos.

Pour un déploiement sans fenêtre :

```powershell
.\Kadr-Setup-0.4.0.exe --quiet --launch
```

Options : `--dir "D:\Outils\Kadr"`, `--no-default`, `--no-startup`, `--desktop`, `--no-runtime` (ne pas installer .NET 10). Une mise à jour silencieuse garde l'apparence choisie dans Kadr. Le journal de l'installation est dans `%TEMP%\Kadr-Setup.log`.

## Lancer Kadr depuis le code

Il faut le SDK .NET 10.

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows\Kadr.exe
```

Pour refaire l'installateur (il sort dans `dist\`) :

```powershell
powershell -ExecutionPolicy Bypass -File build-installer.ps1
```

## Raccourcis

Tous les raccourcis globaux se changent dans Réglages > Raccourcis.

| Raccourci (par défaut) | Effet |
| --- | --- |
| Impr. écran, Win+Maj+S (ou Ctrl+Alt+K) | Capture de zone |
| Ctrl+Impr. écran | Recapture la dernière zone |
| Maj+Impr. écran | Écran entier (celui sous la souris) |
| Ctrl+Alt+S | Capture avec défilement |
| Ctrl+Alt+R / Ctrl+Alt+G | Enregistrer une vidéo / un GIF (de nouveau pour arrêter) |
| Ctrl+Alt+P | Réglages (ou rouvrir Kadr depuis le menu Démarrer) |

Dans l'écran de capture :

| Touche | Effet |
| --- | --- |
| Clic sans glisser | Capture la fenêtre survolée (si la sélection automatique est active) |
| W | Active ou coupe la sélection automatique des fenêtres |
| Maj / Alt pendant le tracé | Carré ou ratio / tracé depuis le centre |
| Flèches (Maj : ×10) | Déplace la zone au pixel près |
| V P L A R E H T N S G B | Déplacer, crayon, ligne, flèche, rectangle, ellipse, surligneur, texte, numéro, projecteur, loupe-bulle, flou |
| Glisser un élément | Le déplace (flèche, trait, forme, texte, numéro, flou, projecteur par son bord) ; pour une loupe : la bulle seule, le petit cercle pour changer de détail, le trait pour tout déplacer |
| Suppr | Efface l'élément sélectionné |
| I | Pipette : prend une couleur de l'image |
| M | Masquer les infos sensibles |
| 1 à 9 | Lancer une recette |
| Entrée ou Ctrl+C | Copier (ou la recette choisie pour Entrée) |
| Ctrl+S / Ctrl+T / Ctrl+P | Enregistrer sous… / copier le texte / épingler |
| Ctrl+D / Ctrl+R / Ctrl+G | Défilement / vidéo / GIF de la zone |
| Ctrl+, | Réglages |
| Ctrl+Z / Ctrl+Y | Annuler / rétablir |
| Échap | Fermer |

Dans le montage, après un enregistrement :

| Touche | Effet |
| --- | --- |
| Espace | Lire ou mettre en pause l'extrait (en boucle) |
| Glisser les poignées | Régler le début et la fin de l'extrait |
| I / O | Début / fin de l'extrait à la tête de lecture |
| ← / → | Image précédente / suivante |
| Entrée ou Ctrl+S | Enregistrer l'extrait dans Vidéos\Kadr |
| Ctrl+C | Copier l'extrait sans l'enregistrer |
| Suppr | Supprimer l'enregistrement |
| Échap | Fermer (l'enregistrement est gardé) |

## Comment ça marche

- **Impr. écran et Win+Maj+S prioritaires** : un crochet clavier bas niveau, sur son propre fil, voit les touches avant les raccourcis des autres applis et avant Windows ; il les avale pour que personne d'autre ne les reçoive (une touche neutre empêche le menu Démarrer de s'ouvrir au relâchement de Win). Il est reposé quand une appli de capture démarre (elle a pu poser le sien devant).
- **Masquage** : l'OCR de Windows lit l'image, puis des règles repèrent e-mails (et le « @ » d'une adresse coupée), clés (sk-…, ghp_…, AKIA…, préfixe_live_…), téléphones (06…, +33 (0)6…, +XX…), cartes (clé de Luhn), IBAN (clé 97), n° de sécu (clé 97), adresses IP, et la valeur qui suit un libellé (« Mot de passe : », « Tél. : », « Identifiant : »…), même dans la colonne voisine d'un tableau. Windows refuse de rendre une ligne qui contient un vrai numéro de carte : Kadr repère ces lignes de texte sautées et les relit par morceaux, en corrigeant les confusions O/0 et I/1. Chaque zone est ensuite recalée sur les pixels du texte : elle englobe les lettres qui dépassent et les chiffres que l'OCR a sautés, et s'arrête avant le mot voisin.
- **Défilement** : la souris est placée au centre de la zone, Kadr envoie la molette, attend la fin du défilement doux, puis aligne chaque image sur la précédente (en-tête et pied fixes repérés, barre de défilement ignorée). Bouger la souris ou Échap arrête.
- **Vidéo** : Media Foundation, l'encodeur H.264 de Windows (matériel quand il existe). **GIF** : encodeur maison, palette exacte pour les interfaces, seules les zones qui changent sont réécrites. Le cadre et la barre de contrôle n'apparaissent pas dans l'enregistrement. L'enregistrement va d'abord dans un dossier temporaire ; rien n'arrive dans Vidéos\Kadr sans « Enregistrer ».
- **Clics et touches** : pendant un enregistrement, des crochets souris et clavier (qui ne bloquent rien) notent les clics et les raccourcis ; Kadr les dessine dans les images enregistrées, jamais à l'écran. Une touche ne s'affiche que dans un raccourci (Ctrl, Alt, Win) ou si elle ne tape pas de texte (Entrée, Échap, Tab, flèches, F1…) : lettres, chiffres, Maj + lettre et AltGr + touche ne s'affichent jamais.
- **Loupe-bulle** : la bulle redessine trois fois plus grand l'image et les éléments posés sur le détail, flous et masques compris. Les loupes sont toujours au-dessus, le voile du projecteur sous les dessins.
- **Montage** : pendant l'enregistrement, Kadr garde une version réduite de chaque image (mémoire bornée) pour l'aperçu et la frise. Couper un MP4 le décode puis le réencode avec Windows ; couper un GIF recompose chaque image et la réécrit, au pixel près.
- **Taille** : Kadr utilise le .NET 10 de Microsoft déjà présent sur le PC. Les seules API Windows modernes utilisées (l'OCR) sont projetées directement dans Kadr.dll ; la vidéo passe par Media Foundation. Résultat : 5 fichiers, 4 Mo installés.

## Mesures sur le PC de développement

Deux écrans (2560×1440 + 1920×1080, soit 4480×1440 px).

| Mesure | Résultat |
| --- | --- |
| Raccourci → écran de capture affiché (barres en verre comprises) | 79 à 144 ms (objectif : moins de 150 ms) |
| Masquage d'une zone 1100×640 (OCR et relecture compris) | 90 à 130 ms |
| Défilement réel d'une fenêtre de test | 37 images assemblées en 6,9 s, hauteur exacte |
| Vidéo réelle de 3 s (640×400) | MP4 de 92 images, GIF de 46 images, relus |
| Vidéo MP4 640×360, 45 images | encodée en 0,5 s |
| Couper 1 s d'une vidéo réelle de 3 s / d'un GIF | 0,23 s / 0,05 s |
| Installateur | 1,9 Mo (Kadr : 5 fichiers, 4 Mo installés ; 72 Mo en 0.2.1) |

## Tests

```powershell
.\bin\Release\net10.0-windows\Kadr.exe --selftest C:\chemin\vers\dossier
```

L'autotest chronomètre une vraie capture puis la jette. Tout le reste se fait sur un bureau de démonstration : barre avant la capture, annotation, déplacement des éléments, roue des couleurs et pipette, export, OCR, masquage (règles, vraie facture et vraie conversation, couverture vérifiée au pixel près), recettes, assemblage du défilement au pixel près, GIF relu, MP4 relu (dimensions, durée, image à l'endroit), montage (GIF et MP4 coupés et vérifiés image par image, enregistrer, copier, supprimer, mémoire de l'aperçu), zone sans trait, sans lignes de souris, thèmes, raccourcis, réglages d'une v0.1, et les écrans en PNG. Il ne touche ni au presse-papiers, ni à vos images, ni à vos réglages.

Essais sur le vrai écran : `--latency-test fichier.txt` (ouverture de l'écran de capture), `--scroll-test dossier` (une fenêtre de test défile quelques secondes, la souris est déplacée puis remise), `--window-test dossier` (photographie les Réglages et une notification), `--record-test dossier` (enregistre 3 s en MP4 puis en GIF, relit les fichiers et en garde une seconde).

`Kadr-Setup.exe --selftest dossier` installe, met à jour (d'une 0.1.0, et sans entrée dans Paramètres > Applications), désinstalle et teste les applis concurrentes dans un bac à sable, vérifie que le Kadr installé réussit son propre autotest, vérifie la détection de .NET 10 et la vérification de signature de Microsoft, puis enregistre les écrans de l'assistant (dont celui d'un PC sans .NET 10).

## Organisation du code

| Fichier | Rôle |
| --- | --- |
| `App.xaml.cs` | Démarrage, instance unique, raccourcis, choix de l'installateur, réglages |
| `Settings.cs`, `Theme.cs` | Réglages enregistrés, thèmes et accent, cadre des fenêtres (Mica) |
| `HotkeyManager.cs` | Raccourcis globaux et crochet Impr. écran / Win+Maj+S |
| `UiKit.cs`, `Glass.cs` | Fenêtre style Mac, contrôles des réglages, verre dépoli |
| `OverlayWindow.cs`, `OverlayView.cs`, `ChromeLayer.cs`, `Annotations.cs` | Écran de capture et annotation |
| `Redactor.cs`, `Ocr.cs` | Masquage des infos sensibles, OCR local |
| `Recipes.cs` | Recettes, copie, style Mac |
| `ScrollCapture.cs` | Défilement et assemblage |
| `Recorder.cs`, `GifWriter.cs`, `MediaFoundation.cs` | Enregistrement, GIF, lecture et écriture MP4 |
| `Clip.cs`, `ClipWindow.cs` | Montage : extrait, copier, enregistrer, supprimer |
| `SettingsWindow.cs`, `HistoryWindow.xaml`, `ResultWindow.cs`, `TrayIcon.cs`, `Toast.cs`, `PinWindow.cs` | Fenêtres, menu, notifications |
| `SelfTest.cs`, `LiveTests.cs` | Autotests |
| `Setup\` | Installateur (.NET Framework 4.8) : `Engine.cs` (installation, mise à jour, applis concurrentes), `Runtime.cs` (.NET 10 de Microsoft), `MainWindow.xaml` (assistant style Mac), `SetupTheme.cs`, `SelfTest.cs` |

## Pas encore dans Kadr

Son dans les vidéos, défilement horizontal, signature de l'installateur (au premier lancement, Windows SmartScreen affiche « Windows a protégé votre ordinateur » : Informations complémentaires > Exécuter quand même).

## Licence

**Tous droits réservés (all rights reserved).** Voir [LICENSE](LICENSE).
