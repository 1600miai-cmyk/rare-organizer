# Rare Organizer

Rare Organizer range les fichiers déposés dans les dossiers choisis par l’utilisateur, par exemple Téléchargements, Bureau ou Vidéos. Chaque dossier est désactivé par défaut et se règle séparément. Le tri s’applique aux fichiers à la racine du dossier surveillé. **Sort existing files** lance explicitement le tri des fichiers déjà présents à cet endroit.

Le moteur attend que les écritures se terminent, réutilise les sous-dossiers de destination et suffixe les doublons en préservant les fichiers existants. Les modèles `.obj` attendent leurs matériaux `.mtl` dans le même dossier source. Le groupe part dans **Modèles 3D** en gardant les noms d’origine.

## Architecture à préserver

- **C# et .NET Framework**. `build.ps1` utilise `csc.exe` fourni par Windows. Le moteur utilise les API Win32 pour la zone de notification. L’interface WPF se lance dans un processus distinct via `--window`, à partir du même `RareOrganizer.exe`. Fermer ou réduire la fenêtre libère ce processus. `--background` démarre uniquement le moteur, et **Quit** dans la zone de notification l’arrête.
- **Tri piloté par les événements**. `Worker.cs` utilise `FileSystemWatcher` et un seul minuteur partagé, avec une échéance par dossier. Un changement réveille le dossier concerné. Le minuteur sert à laisser les fichiers se stabiliser ou à retenter une opération. Un fichier encore ouvert est réessayé de moins en moins souvent, au plus toutes les 10 secondes. Un téléchargement signalé comme partiel attend la prochaine notification de Windows. Conserver ce fonctionnement léger au repos.
- **Frontières du tri**. Garder la surveillance non récursive, la vérification des fichiers ouverts et la protection contre les écrasements. Les raccourcis (`.lnk`, `.url`) restent à leur place. Conserver le regroupement OBJ et MTL dans `ModelBundles.cs` ainsi que le réglage explicite pour le tri des fichiers anciens.
- **Contrat d’installation et de mise à jour**. Conserver `RareOrganizer.exe`, la clé de désinstallation utilisateur `RareOrganizer`, les réglages dans `%LOCALAPPDATA%\Rare Organizer\settings.json` et le mode silencieux `/S`. L’installeur NSIS utilise la fenêtre commune Rare. L’updater du menu **i** utilise les releases d’Organizer et vérifie la taille et le SHA-256 de l’installeur avant son exécution.

Repère pour une mesure de performance sur Windows 11. Le moteur seul utilise environ 4,7 Mio de mémoire privée résidente au repos (v1.0.0). Mesurer fenêtre fermée après un changement du moteur.

## Pour l’intégration dans Rare Launcher

Ajouter cette entrée au tableau `apps` de `rare-launcher/catalog.json` et copier `design/rare-organizer.png` vers `icons/rare-organizer.png` dans le launcher.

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

Le catalogue pointe vers le [dépôt public de Rare Organizer](https://github.com/1600miai-cmyk/rare-organizer). Chaque [release](https://github.com/1600miai-cmyk/rare-organizer/releases/latest) fournit l’installeur et `SHA256SUMS.txt`. Vérifier dans le launcher que la fiche détecte la release et l’installation existante, puis qu’elle ouvre le bon exécutable. La configuration facultative de `tools/projects.json` est dans le [guide de développement](docs/DEVELOPMENT.md#intégration-dans-rare-launcher).

Pour une modification du moteur ou de l’installeur, relancer `tests/run.ps1` et tester `tests/installer.ps1` dans un profil Windows de test.
