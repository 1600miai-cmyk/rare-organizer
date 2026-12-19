# Rare Organizer

Rare Organizer trie les nouveaux fichiers dans les sous-dossiers des emplacements que tu actives sur Windows 10 et Windows 11. L’interface est en anglais, comme Rare Sniffer et Rare Cutter.

## Utilisation

1. Installe l’app avec le fichier `RareOrganizer-Setup-<version>.exe` de la release GitHub.
2. Active **Downloads**, **Desktop**, **Videos** ou un autre emplacement. **Add folder** permet de choisir un dossier supplémentaire.
3. Dépose ou télécharge des fichiers. Après quelques secondes de stabilité, chaque fichier rejoint un sous-dossier de son emplacement d’origine.
4. Décoche un emplacement pour arrêter son tri. **Sort existing files** applique le tri aux fichiers déjà présents dans les emplacements actifs. Une fenêtre dans le style de l’app demande d’abord confirmation.

Fermer ou réduire la fenêtre libère le processus de l’interface. Le moteur de tri continue dans la zone de notification. **Start with Windows** démarre le moteur à l’ouverture de la session. Utilise **Quit** dans le menu de l’icône pour l’arrêter.

Le bouton **i** à côté du nom ouvre le menu **Check for updates**, qui vérifie les releases de `1600miai-cmyk/rare-organizer`. Quand une version est proposée, **Install v…** vérifie la taille et le SHA-256 de l’installeur GitHub avant de l’exécuter. L’app installée se rouvre ensuite avec tes réglages.

| Fichiers | Destination |
| --- | --- |
| Photos et images | Images |
| Musique et sons | Audio |
| Vidéos | Vidéos |
| Documents et tableaux | Documents |
| ZIP | Zip |
| Autres archives | Archives |
| Modèles OBJ et matériaux MTL associés | Modèles 3D, avec un dossier par ensemble |
| MSI, MSIX et EXE identifiés comme installateurs | Installeur |
| Autres exécutables | .exe |
| Extensions non répertoriées | Sous-dossier portant l’extension |
| Fichiers sans extension | Sans extension |

L’app réutilise les sous-dossiers existants et renomme les doublons avec un suffixe comme ` (2)`. Elle traite les fichiers directement présents dans chaque emplacement sélectionné. Elle laisse de côté les raccourcis (`.lnk`, `.url`), les fichiers système, masqués, les liens de système de fichiers et les fichiers temporaires de téléchargement. Pour les `.exe`, elle reconnaît les installateurs à partir du nom et de la description Windows du fichier. Un installeur sans indice distinctif peut finir dans `.exe`.

Pour un OBJ, l’app attend les fichiers MTL déclarés dans `mtllib` dans le même emplacement. Sans déclaration, elle cherche le MTL du même nom. Les fichiers du groupe gardent leur nom d’origine dans le dossier de destination.

## Compilation

Sous Windows, `.\build.ps1` produit `bin\RareOrganizer.exe` avec le compilateur du .NET Framework. Le moteur utilise les notifications de fichiers et la zone de notification Win32. Quand on ouvre la fenêtre, le même exécutable lance l’interface WPF dans un processus distinct. Le moteur reste actif quand l’interface se ferme.

`.\build-installer.ps1 -Compiler C:\chemin\vers\makensis.exe -LauncherSource C:\chemin\vers\rare-launcher` produit l’installeur avec la fenêtre commune Rare et `SHA256SUMS.txt` dans `bin`. L’installeur et le désinstalleur acceptent `/S` et fonctionnent avec les droits de l’utilisateur.

Pour publier une mise à jour, augmente la version dans `src/Program.cs`, compile l’installeur, puis crée une release GitHub avec le tag `vX.Y.Z` et joins `RareOrganizer-Setup-X.Y.Z.exe` et `SHA256SUMS.txt`.

## Vérification

Les cibles desktop sont Windows 10 22H2 et Windows 11, en 64 bits. `.\tests\run.ps1` vérifie le tri, les dossiers existants, les paires OBJ et MTL, les téléchargements partiels, la planification du moteur et les métadonnées de mise à jour.

Le workflow GitHub exécute ces tests et vérifie l’installation, le démarrage en arrière-plan et la désinstallation sur Windows Server 2022 et 2025. Les tests sur les éditions desktop Windows 10 et 11 se font sur une machine ou une VM de chaque version. `.\tests\installer.ps1 -Installer <fichier.exe>` est prévu pour un profil Windows de test sans installation existante.

## Intégration dans Rare Launcher

Pour afficher l’app dans Rare Launcher, ajouter cette entrée au tableau `apps` de son catalogue.

~~~json
{
  "id": "rare-organizer",
  "name": "Rare Organizer",
  "tagline": "Sort new files automatically.",
  "repo": "rare-organizer",
  "installer": "RareOrganizer-Setup-{version}.exe",
  "type": "nsis",
  "uninstallKey": "RareOrganizer",
  "exe": "RareOrganizer.exe",
  "background": "--background",
  "windows": 17763
}
~~~

Copier `design/rare-organizer.png` dans `icons/rare-organizer.png` côté launcher. Pour utiliser son script de publication, ajouter cette entrée dans `tools/projects.json`.

~~~json
"rare-organizer": {
  "title": "Rare Organizer",
  "repo": "rare-organizer",
  "versionFile": "src/Program.cs",
  "versionPattern": "AssemblyVersion\\(\"(\\d+\\.\\d+\\.\\d+)\\.0\"\\)",
  "build": ["./tests/run.ps1", "./build-installer.ps1 -EngineOnly -Compiler $env:NSIS"],
  "icon": "design/RareOrganizer.ico",
  "output": "bin",
  "installer": "RareOrganizer-Setup-{version}.exe",
  "extras": []
}
~~~
