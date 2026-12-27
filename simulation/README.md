# Simulation — Windows Sandbox

Environnement jetable pour tester BrowserRouter sans toucher au poste : pas de config modifiée sur l'hôte, pas de navigateur par défaut changé. Linux : [test de bout en bout](#linux--test-de-bout-en-bout) en bash, dans un compte jetable. macOS : [en CI seulement](#macos--test-de-bout-en-bout).

## Prérequis

- Windows 10/11 Pro ou Entreprise, virtualisation activée.
- Fonctionnalité Windows Sandbox (admin, puis redémarrage) :
  ```powershell
  Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All
  ```
- SDK .NET 8+ sur l'hôte : la sandbox n'a pas le runtime .NET 8, donc tout est publié en self-contained. `browserrouter.exe` est publié comme la version livrée (Native AOT, qui demande les outils C++ de Visual Studio). Sans ces outils : `.\build.ps1 -RouterVariant single-r2r-trim`.

## Utilisation

```powershell
cd simulation
.\New-Sandbox.ps1 -Template Basic -Build -Launch   # build + génère generated\Basic.wsb + démarre
```

La sandbox démarre et `setup.ps1` s'ouvre au logon dans une fenêtre PowerShell visible : chaque étape s'y affiche en direct (`[mm:ss] == étape ==`, barre de progression pendant les téléchargements). La fenêtre de la `LogonCommand` est cachée par Windows Sandbox, elle ne fait donc que relancer `setup.ps1` via `Start-Process powershell.exe -NoExit`. À la fin, `report.txt` (ou l'aide du template `Chrome`) s'affiche dans cette même fenêtre, qui reste ouverte (Notepad n'existe pas dans la sandbox Windows 11). Compter environ 40 s pour `Basic`.
Les résultats restent sur l'hôte dans `results\<horodatage>-<scénario>\` : `report.txt`, `fakechrome.jsonl`, `config.json` (avant) et `config-after.json` (après les cas), `setup.log`, et pour le menu contextuel `context-menu.txt` (sortie de `--add-context-menu`) et `context-menu-tree.txt` (menu classique complet de chaque fichier testé, tel que le shell le construit).

Une seule sandbox à la fois. Tout est effacé à la fermeture, sauf `results\`. Après une fermeture forcée, attendre une vingtaine de secondes avant d'en relancer une ; sinon elle peut rester bloquée au démarrage.

## Templates

| Template | Réseau | Chrome | Usage |
|---|---|---|---|
| `Basic` | coupé | faux (`SimHelper` renommé `chrome.exe`) | cas automatiques de `scenarios\basic.json`, PASS/FAIL |
| `Chrome` | activé | vrai (MSI de `installers\`, sinon téléchargé) | tests manuels avec de vraies applications client (voir ci-dessous), fenêtre PowerShell avec commandes d'exemple |
| `Modern` | coupé | faux | menu contextuel moderne de Windows 11 (voir ci-dessous) : package d'identité non signé + DLL COM, PASS/FAIL, puis Explorateur ouvert pour un contrôle visuel |

### Menu contextuel moderne (template `Modern`)

```powershell
.\New-Sandbox.ps1 -Template Modern -Build -Launch   # build.ps1 -ModernContextMenu : DLL + .msix (SDK Windows requis)
```

`modern-menu.ps1` copie `browserrouter.exe`, `BrowserRouter.Shell.dll`, `BrowserRouter.Shell.msix` et `browserrouter.png` dans `C:\Program Files\BrowserRouter`, enregistre le package non signé (`Add-AppxPackage -AllowUnsigned -ExternalLocation` ; l'utilisateur de la sandbox est administrateur), lance `--add-modern-context-menu`, puis joue les cas de `scenarios\modern.json` dans le menu construit par le shell (`ShellMenu.cs`, qui voit aussi les verbes `IExplorerCommand` des packages) : entrée cochée (`expectChecked`), clic qui lance `--set-app` (`invoke`, `expectRule`, `expectNoRule`). Résultats : `report.txt`, `package.txt`, `modern-menu.txt`, `modern-menu-tree.txt` (`[x]` = coché), `config-after.json`. L'Explorateur s'ouvre ensuite sur `C:\SimLocal\callers` : clic droit sur `Postman.exe` pour voir le menu moderne.

### Applications client (template `Chrome`)

`setup.ps1` installe en silencieux les applications de la section `apps` de `scenarios\chrome.json`, téléchargées depuis Internet à chaque sandbox (rien dans le dépôt). Ce sont des applications légères et courantes qui ouvrent des liens ; `chrome.json` a une règle pour chacune :

| Application | Exe | Source | Règle |
|---|---|---|---|
| VS Code | `Code.exe` | update.code.visualstudio.com (installeur machine) | `Profile 3` |
| Claws Mail | `claws-mail.exe` | dernière version de claws-mail.org/win32 | `Profile 5` |
| Logseq | `Logseq.exe` | dernière release GitHub (NSIS) | `Profile 6` |
| Notepad++ | `notepad++.exe` | dernière release GitHub | fenêtre privée |
| Thunderbird | `thunderbird.exe` | download.mozilla.org (fr) | `Profile 5` |

Compter quelques minutes selon la connexion (environ 400 Mo au total). Une application en échec n'arrête pas les autres : le bilan est affiché et écrit dans `results\...\apps.txt`. Une fois BrowserRouter choisi comme navigateur par défaut, ouvrir un lien depuis l'application (menu Aide, lien dans une note ou un mail).

Format d'une entrée :

```json
{
  "name": "Logseq",
  "exe": "Logseq.exe",                 // cherché sous Program Files et %LOCALAPPDATA%\Programs après installation
  "github": "logseq/logseq",           // ou "url" (lien direct) ou "page" (page HTML : lien de version la plus haute)
  "pattern": "^Logseq-win-x64-.*-nsis\\.exe$",  // nom de l'asset GitHub / du lien de la page
  "args": "/S"                         // arguments d'installation silencieuse (.msi : /qn automatique)
}
```

Pour éviter un téléchargement, déposer l'installeur dans `installers\` : un fichier dont le nom correspond à `pattern` est utilisé en priorité.

Les `templates\*.wsb.template` contiennent les placeholders `{{SIM_ROOT}}` et `{{RESULTS_DIR}}` : un `.wsb` exige des chemins absolus, `New-Sandbox.ps1` les remplace et écrit `generated\<Template>.wsb` (double-cliquable ensuite).

Dossiers mappés dans la sandbox :

| Hôte | Sandbox | Accès |
|---|---|---|
| `out\` | `C:\Sim\out` | lecture |
| `scripts\` | `C:\Sim\scripts` | lecture |
| `scenarios\` | `C:\Sim\scenarios` | lecture |
| `installers\` (Chrome) | `C:\Sim\installers` | lecture |
| `results\` | `C:\Results` | écriture |

## SimHelper

Un seul petit exe (`tools\SimHelper`), copié sous plusieurs noms dans `C:\SimLocal` :

- **appelant** (`Postman.exe`, `code.exe`, `Unknown.exe`) : joue l'app qui ouvre un lien.
  - `call --exec <browserrouter.exe> <url>` : lance le routeur en enfant direct.
  - `call --cmd <browserrouter.exe> <url>` : via `cmd.exe /c` (parent intermédiaire, étape 2).
  - `call --sh <browserrouter> <url>` et `call --xdg-open <url>` : Linux seulement (voir [Linux](#linux--test-de-bout-en-bout)).
  - `call --shell <url>` : `ShellExecute`, passe par le navigateur par défaut. Template `Chrome` uniquement : `setup.ps1` y lance `browserrouter --register --machine` (l'utilisateur de la sandbox est administrateur ; HKLM est nécessaire pour apparaître dans Paramètres sur Windows 11 24H2+) et ouvre les paramètres, il reste à choisir BrowserRouter pour HTTP/HTTPS à la main.
- **faux navigateurs** (`chrome.exe`, `msedge.exe`, `firefox.exe`) : écrivent leurs arguments en JSON dans `%FAKECHROME_LOG%`. Le scénario `Basic` déclare Edge et Firefox dans `browsers` avec ces chemins.

## Ajouter un cas

Dans `scenarios\basic.json`, section `cases` :

```json
{
  "name": "mon-cas",
  "caller": "Postman.exe",            // doit figurer dans "callers"
  "mode": "exec",                     // exec | cmd | shell | dryrun (browserrouter --test, sans caller)
                                      // | menutree | contextmenu | removemenu (voir Menu contextuel)
  "url": "https://example.com/?code=X",
  "expectProfile": "Profile 2",       // null = Chrome sans --profile-directory
  "expectBrowser": "msedge.exe",      // optionnel : chrome.exe (défaut), msedge.exe ou firefox.exe
  "expectIncognito": false,           // optionnel : true = fenêtre privée attendue
  "skip": "raison"                    // optionnel : cas pas encore supporté
}
```

Vérifié pour chaque cas : navigateur lancé, profil reçu (`--profile-directory` ou `-P`), fenêtre privée (`--incognito`, `--inprivate` ou `-private-window`), URL intacte en dernier argument (derrière `--single-argument`, `-url` ou `-private-window`), et **aucun fichier autre que `config.json`** dans `%APPDATA%\BrowserRouter` (vie privée : pas de log, pas d'historique).
### Menu contextuel

Le menu est celui que construit vraiment le shell (menu classique, « Afficher d'autres options » sur Windows 11) : `scripts\ShellMenu.cs`, chargé par `Add-Type`, passe par `IContextMenu` et lit les sous-menus. `--add-context-menu` est lancé une fois avant les cas si le scénario en contient. Les profils affichés viennent de faux fichiers créés par `setup.ps1` : `chromeProfiles` (`Local State`), `firefoxProfiles` (`profiles.ini`), et `shortcuts` crée des `.lnk` vers les appelants.

```json
{ "name": "arbre", "mode": "menutree", "target": "Slack.lnk",
  "expectItems": [["BrowserRouter", "Chrome", "Profile 2 (Travail & Co)"]],
  "expectMissing": [["BrowserRouter", "Firefox", "100% off"]] }

{ "name": "clic", "mode": "contextmenu", "target": "Slack.exe",
  "menu": ["BrowserRouter", "Chrome", "Profile 2 (Travail & Co)"],
  "caller": "Slack.exe", "url": "https://example.com/", "expectProfile": "Profile 2" }

{ "name": "retrait", "mode": "removemenu", "target": "Slack.exe" }
```

- `menutree` : BrowserRouter apparaît une seule fois dans le menu de `target`, les chemins `expectItems` existent, les `expectMissing` non.
- `contextmenu` : clique sur `menu` dans le menu de `target` (le shell lance `browserrouter --set-app`), vérifie que `config.json` a changé, puis route `url` depuis `caller` comme en mode `exec`.
- `removemenu` : `--remove-context-menu`, puis plus aucune clé ni entrée BrowserRouter.

En mode `dryrun`, on vérifie à la place que la sortie de `--test` (lue par un pipe) affiche le profil attendu, que Chrome n'est pas lancé, et la même absence de fichier.

## Limites

- Le hash `UserChoice` empêche de définir le navigateur par défaut par script : le mode `shell` demande un choix manuel dans `ms-settings:defaultapps` à chaque nouvelle sandbox.
- Les scripts exécutés dans la sandbox (`scripts\*.ps1`) tournent sous Windows PowerShell 5.1 : les garder en ASCII.
- Les applications client dépendent des sites des éditeurs : un changement de nom de fichier ou d'arguments silencieux casse l'entrée concernée (signalée `FAILED`), pas le reste du setup.

## Linux : test de bout en bout

`linux/e2e.sh` (bash) est l'équivalent du scénario `Basic`, sans sandbox : tout se passe dans un compte jetable sous `/tmp` (`HOME`, `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `XDG_DATA_DIRS`, `PATH` isolés), le vrai compte n'est pas touché. La CI le lance sur `ubuntu-latest` et `ubuntu-24.04-arm` (jobs `End-to-end`), par utilisateur puis `--all-users`.

```bash
sudo apt install clang zlib1g-dev xdg-utils libglib2.0-bin desktop-file-utils jq   # Debian / Ubuntu
simulation/linux/e2e.sh                 # publie (Native AOT + SimHelper linux-x64) puis joue scenarios/linux.json
simulation/linux/e2e.sh --skip-build    # rejoue avec les binaires de simulation/out/linux
simulation/linux/e2e.sh --all-users     # install.sh --all-users : écrit dans /usr/local (sudo), conteneur ou VM jetable seulement
```

Dans un conteneur, depuis la racine du dépôt :

```bash
docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 bash -c \
  'apt-get update && apt-get install -y clang zlib1g-dev xdg-utils libglib2.0-bin desktop-file-utils jq && simulation/linux/e2e.sh --all-users'
```

1. **Installation :** `build/install.sh --binary … --yes`. Vérifie le binaire, la ligne `Exec` et `MimeType` de `browserrouter.desktop`, `xdg-settings get default-web-browser` = `browserrouter.desktop`, les entrées `x-scheme-handler/http(s)` de `mimeapps.list`, et que `text/html` n'est pas associé.
2. **Cas** de `scenarios/linux.json` (même format que `basic.json`, `{{FAKEBIN}}` remplacé par le dossier des faux navigateurs) : `SimHelper` renommé `Postman`, `code`, `Unknown` joue l'appelant ; `google-chrome`, `microsoft-edge`, `firefox` sont des copies de `SimHelper` qui notent leurs arguments. Modes :
   - `xdg-open` : `call --xdg-open <url>`, xdg-open générique (pas de bureau détecté) qui lance la ligne `Exec` du `.desktop` par défaut ;
   - `gio` : idem avec `XDG_CURRENT_DESKTOP=GNOME`, donc `xdg-open` → `gio open` ;
   - `kde` et `kde-systemd` : idem avec `XDG_CURRENT_DESKTOP=KDE`, donc `xdg-open` → `kde-open` (vrais outils KDE, sans écran), sur un bus D-Bus privé (KDE lance le routeur lui-même) ou sur celui de la session `systemd --user` (comme sous Plasma). KDE peut perdre l'appelant : `expectProfileIfCallerLost` donne le profil accepté dans ce cas, et le rapport affiche `(caller lost)` ;
   - `sh` : `call --sh <browserrouter> <url>`, via `/bin/sh -c` ; `exec` : enfant direct ; `dryrun` : `browserrouter --test`.
   
   Mêmes vérifications que sous Windows, et aucun fichier autre que `config.json` dans `~/.config/BrowserRouter`.
3. **Menu contextuel (étape 6d) :** faux `dolphin` et `nautilus` (scripts vides) dans `PATH`, faux `Local State` de Chrome, puis `browserrouter --add-context-menu`. Vérifie le service menu Dolphin (exécutable, `X-KDE-Submenu`, ligne `Exec` d'un profil) et les scripts Nautilus ; lance un script Nautilus sur un lanceur `insomnia.desktop` (chemin relatif, comme Nautilus), vérifie la règle écrite puis qu'un clic de `Insomnia` par `xdg-open` l'applique ; lance la ligne `Exec` de l'action « Aucune règle » de Dolphin et vérifie que la règle a disparu ; `--remove-context-menu` ne laisse que le script de l'utilisateur (`my-script`). Le menu est recréé avant la désinstallation.
4. **Désinstallation :** `build/install.sh --uninstall --yes`. Plus de binaire, de `.desktop` ni de menu contextuel, plus aucune mention de `browserrouter.desktop` dans la configuration XDG ; le faux navigateur `fakefox.desktop` redevient celui par défaut ; `config.json` est conservé.

Résultats dans `results/linux-<horodatage>/` : `report.txt`, `install.txt`, `uninstall.txt`, `context-menu*.txt`, `fakebrowser.jsonl`, sortie de chaque cas. En cas d'échec (ou avec `--keep`), le compte jetable est conservé et son chemin affiché.

Pas de serveur X : `xdg-open` veut seulement une variable `DISPLAY` (`:99` par défaut), rien ne s'y connecte. Les cas `gio` sont ignorés si `gio` (`libglib2.0-bin`) manque. Les cas `kde` et `kde-systemd` sont ignorés sans `kde-open` (`kde-cli-tools`), `dbus-run-session` (`dbus-daemon`) ou bus `systemd --user`.

## Vrais navigateurs

`real-browsers.ps1` (PowerShell 7, **en CI seulement** : il écrit dans le vrai compte et arrête les navigateurs) ouvre des pages d'un serveur local dans les vrais Chrome, Edge et Firefox de la machine, sous Windows, Linux (`xvfb-run`) et macOS. Les autres tests ne vérifient que les arguments reçus par de faux navigateurs. Pour chaque navigateur : page dans un profil, navigateur fermé puis ouvert ; navigation privée ; page sans profil. Chaque page doit être chargée, et l'historique du profil contenir les pages normales mais pas la page privée.

## macOS : test de bout en bout

`macos/e2e.sh` (bash) tourne sur `macos-latest` (Apple Silicon) et `macos-15-intel`, après les tests unitaires du même job, par utilisateur puis `--all-users`. **En CI seulement** (il refuse de démarrer sans `CI=true`) : LaunchServices ne connaît que le vrai compte, le script y remplace `config.json`, change le navigateur par défaut et répond à la confirmation du système.

- **Appelants :** des applets AppleScript (`Postman.app`, `Code.app`, `Unknown.app`), avec chacun son identifiant, qui ouvrent l'URL par `NSWorkspace` et restent ouverts 3 s. Ce sont de vrais expéditeurs d'Apple Events.
- **Navigateurs :** des scripts shell déclarés dans `browsers`, qui notent leurs arguments. La ligne entière est comparée.
- **Étapes :** installation (`--no-default` ne change pas le navigateur par défaut), cas de routage, commande `open` (une puis deux URL), `--test`, `--register` avec la confirmation du système, lien ouvert par le navigateur par défaut, `--set-app` sur un `.app`, action rapide du Finder (choisie dans les menus du vrai Finder, puis cible choisie dans la liste affichée), désinstallation, puis réinstallation : macOS a retenu le choix du navigateur, rendu à Safari avant de tout retirer. Après chaque clic : processus terminé, aucun fichier autre que `config.json`.

Résultats dans les artefacts `e2e-macos-latest` et `e2e-macos-15-intel` : `report.txt`, `install.txt`, `register.txt`, `fakebrowser.tsv`…
