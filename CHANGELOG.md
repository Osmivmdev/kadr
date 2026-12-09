# Historique des versions

## 0.4.0 — 9 décembre 2026

- **Projecteur** (touche S) : tout s'assombrit sauf la zone tracée ; plusieurs projecteurs éclairent leurs zones ensemble. On dessine librement dedans, son bord se saisit pour le déplacer.
- **Loupe-bulle** (touche G) : un détail agrandi trois fois dans une bulle reliée à sa place par un trait. On glisse du détail jusqu'à l'endroit voulu pour la bulle, ou un simple clic la pose à côté. Glisser la bulle la déplace seule, glisser le petit cercle change le détail agrandi. Sa taille suit l'épaisseur choisie. Les flous et masques posés sur le détail apparaissent aussi dans la bulle : rien de masqué n'y réapparaît en grand.
- **Clics et raccourcis dans les vidéos et GIF** : un cercle jaune à chaque clic (rouge pour le clic droit), un point tant que le bouton reste enfoncé, et les raccourcis (Ctrl+C, Alt+Tab, Entrée…) en touches en bas de l'image. Les lettres tapées seules ne s'affichent jamais (mots de passe). Deux interrupteurs dans Réglages > Capture et vidéo.
- Les flous restent sous les dessins : une flèche posée sur une zone floutée reste visible.

## 0.3.1 — 9 décembre 2026

- **Lignes qui suivent la souris désactivables** : les deux grands traits, horizontal et vertical, affichés pendant le tracé de la zone peuvent être retirés (Réglages > Capture et vidéo). La loupe reste.

## 0.3.0 — 9 décembre 2026

- **Montage des vidéos et des GIF** : à la fin d'un enregistrement, une fenêtre montre l'aperçu et une frise. Deux poignées (ou « 3 s · 5 s · 10 s ») gardent seulement un extrait.
- **Copier sans enregistrer, ou supprimer** : « Copier » met l'extrait dans le presse-papiers sans rien ranger dans Vidéos\Kadr ; « Supprimer » jette l'enregistrement. Réglage « Après un enregistrement » : ouvrir le montage, enregistrer directement ou copier seulement.
- **Installateur de 1,9 Mo au lieu de 72 Mo** : Kadr utilise le .NET 10 de Microsoft ; s'il manque, l'installateur le télécharge chez Microsoft, vérifie sa signature et l'installe.
- **Réglages sans faire de capture** : rouvrir Kadr depuis le menu Démarrer (ou le Bureau) ouvre ses Réglages. Au démarrage de Windows, Kadr reste discret.
- **Zone sans trait** (option) : seules les poignées marquent la zone choisie.
- Vidéo encodée et relue par Media Foundation ; durées des GIF exactes (plus de dérive à l'arrondi).

## 0.2.1 — 7 décembre 2026

- **Barre avant la capture** : en bas de l'écran, avant même de tracer la zone : zone, défilement, vidéo, GIF, sélection automatique des fenêtres, écran entier et Réglages.
- **Impr. écran et Win+Maj+S réservées à Kadr** : les deux touches ouvrent Kadr et ne parviennent plus à l'Outil Capture de Windows, à ShareX ou à Lightshot (chacune se désactive dans Réglages > Général).
- **Réglages partout** : Ctrl+Alt+P depuis n'importe où, Ctrl+, dans l'écran de capture, et une vraie roue dentée comme icône.
- **Éléments déplaçables** : flèches, traits, rectangles, ellipses, textes, numéros et flous se déplacent à la souris (Suppr pour effacer, Ctrl+Z pour revenir).
- **Couleurs libres** : roue des couleurs avec curseur de luminosité, code hexadécimal, pipette (touche I) et dernières couleurs utilisées.
- **Sélection automatique des fenêtres** activable ou non (touche W ou Réglages > Capture).
- **Masquage affiné** : repère les marqueurs (@, +33, +XX, « Tél. : », « Mot de passe : », « N° de sécu : »…), les numéros de sécu (clé vérifiée), les adresses IP et les identifiants ; les adresses coupées en morceaux et les chiffres que l'OCR de Windows saute sont masqués en entier, au pixel près, sans déborder sur les mots voisins.
- **Enregistrement** : bouton « Terminer » bien visible et vraie icône de pause.

## 0.2.0 — 7 décembre 2026

- **Interface style Mac** : fenêtres à feux tricolores sur fond Mica (Windows 11), barres de l'écran de capture en verre dépoli, menu et notifications arrondis, Réglages façon macOS.
- **Thèmes** : clair, sombre ou comme Windows, et couleur d'accent au choix (8 couleurs, celle de Windows, ou un code hexadécimal).
- **Réglages** : depuis le menu de l'icône, l'écran de capture (bouton roue dentée ou Ctrl+,) ou l'installateur.
- **Raccourcis modifiables**, et Impr. écran qui passe devant ShareX, Lightshot ou l'Outil Capture même s'ils l'utilisent.
- **Masquage automatique** : e-mails, clés d'API, mots de passe, cartes bancaires et IBAN pixellisés avant la copie (touche M dans l'écran de capture).
- **Capture avec défilement** : Kadr fait défiler une page ou une conversation et assemble une seule image.
- **Vidéo MP4 et GIF** d'une zone de l'écran.
- **Recettes** : des actions enchaînées après la capture (masquer, embellir style Mac, copier, enregistrer, lire le texte, épingler).
- **Installateur** : met à jour Kadr au même endroit s'il est déjà installé, et propose de désinstaller les autres applis de capture.

## 0.1.0 — 6 décembre 2026

- Première version : capture de zone sur un écran figé, annotation directe, copie et enregistrement, OCR local, épingles et historique des captures avec recherche dans le texte.
- Installateur autonome (rien d'autre à installer sur Windows 10 et 11).
