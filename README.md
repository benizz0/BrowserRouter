# <img src="docs/icon.png" alt="" width="48" height="48" align="absmiddle"> BrowserRouter

[![CI](https://github.com/benizz0/BrowserRouter/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/benizz0/BrowserRouter/actions/workflows/ci.yml)

Navigateur par défaut « aiguilleur » pour Windows, Linux et macOS : chaque lien `http`/`https` s'ouvre dans le **bon navigateur et le bon profil selon l'application qui l'a demandé**, ou selon l'URL.

Cas typique : Postman, VS Code ou un autre outil lance son flux OAuth via `ShellExecute`. Le lien part vers le navigateur par défaut, qui l'ouvre dans le dernier profil utilisé, rarement le bon. BrowserRouter est enregistré comme navigateur par défaut : il identifie le processus appelant, choisit la cible d'après tes règles (navigateur, profil, navigation privée), puis lance le navigateur avec les bonnes options.

```
Postman.exe ──ShellExecute──▶ browserrouter "https://…" ──▶ chrome.exe --profile-directory="Profile 2" --single-argument "https://…"
```

## Fonctionnalités

- **Règles par application** (`process` : nom d'exe ou chemin complet) et/ou **par URL** (`urlContains`), combinables. La première règle qui correspond l'emporte.
- **Plusieurs navigateurs** : Chrome, Edge, Brave, Firefox, et tout dérivé de Chromium (Vivaldi, Chromium…) déclaré par son chemin. Le chemin de chaque navigateur est détecté automatiquement.
- **Cible par règle, toute facultative** : navigateur, profil, navigation privée. Une cible **par défaut** s'applique quand aucune règle ne correspond.
- **Remontée des parents** (4 niveaux sous Windows, 6 sous Linux et macOS) avec une liste de processus intermédiaires à ignorer (`cmd.exe`, `rundll32.exe`… ; `xdg-open`, `gio`, `sh`… sous Linux).
- **Aucune trace** : rien n'est écrit sur disque à chaque clic, rien n'est envoyé sur le réseau.
- **Rapide** : exe natif de 3 Mo (Native AOT), environ 30 ms par clic.
- **Commandes** pour l'installer et le régler : `--register`, `--list-profiles`, `--config`, `--test` (simulation d'une décision), `--set-app` (règle d'une application, sans perdre les commentaires de `config.json`).
- **Menu contextuel** : clic droit sur un `.exe` ou un raccourci, puis BrowserRouter, navigateur et profil. La règle de l'application est écrite dans `config.json` (`--add-context-menu`). Sous Linux : Dolphin et Nautilus, sur un exécutable ou un lanceur `.desktop`. Sous macOS : action rapide du Finder, sur une application.
- **Menu contextuel moderne (Windows 11)** : entrée BrowserRouter au premier niveau du menu, avec la cible actuelle de l'application cochée (`install.ps1 -AllUsers -ModernContextMenu`).
- **Un clic n'est jamais perdu** : si le navigateur demandé est inconnu ou ne démarre pas, BrowserRouter se replie sur la cible par défaut, puis sur Chrome, puis sur tout navigateur installé, sans profil.
- **Linux** : même configuration et mêmes règles ; installation par `build/install.sh` (fichier `.desktop`, navigateur par défaut après confirmation).
- **macOS** : même configuration et mêmes règles, par nom d'application ou identifiant ; `build/install.sh` construit et installe `BrowserRouter.app`.

Windows 10/11 x64, Linux x64 / arm64 ([détails](#linux)), macOS 12+ ([détails](#macos)). Menu moderne avec coche : Windows 11 seulement.

## Démarrage rapide

Prérequis pour compiler : SDK .NET 8 ou plus récent, PowerShell 7, et les outils C++ de Visual Studio (Build Tools, charge de travail « Développement Desktop en C++ ») pour Native AOT.

```powershell
git clone https://github.com/benizz0/BrowserRouter.git
cd BrowserRouter
build\install.ps1 -AllUsers
```

1. **Installation :** `install.ps1 -AllUsers` publie l'exe, le copie dans `C:\Program Files\BrowserRouter\`, ajoute ce dossier au PATH machine et enregistre BrowserRouter comme navigateur (une invite UAC). Il retire aussi une éventuelle installation par utilisateur, et recrée les menus contextuels déjà présents avec l'exe machine.
2. **Navigateur par défaut :** dans la page **Paramètres > Applications par défaut > BrowserRouter** qui s'ouvre, choisis BrowserRouter pour **HTTP** et **HTTPS**. Windows protège ce choix (hash `UserChoice`) : il est forcément manuel, et BrowserRouter ne le contourne pas.
3. **Profils :** dans un nouveau terminal, liste les profils de chaque navigateur utilisé :
   ```powershell
   browserrouter --list-profiles chrome
   browserrouter --list-profiles edge
   browserrouter --list-profiles firefox
   ```
4. **Règles :** ouvre la configuration avec l'éditeur associé aux `.json`. Elle est créée à partir d'un modèle commenté si elle n'existe pas.
   ```powershell
   browserrouter --config
   ```
5. **Vérification :** contrôle une décision sans ouvrir Chrome :
   ```powershell
   browserrouter --test "https://login.microsoftonline.com/" | Out-Host
   ```

**Mise à jour :** relancer `build\install.ps1 -AllUsers`. Les menus contextuels déjà présents sont rafraîchis (navigateurs, profils).

**Désinstallation :** choisir un autre navigateur par défaut, puis lancer `build\install.ps1 -AllUsers -Uninstall`. Les menus contextuels sont retirés ; la configuration (`%APPDATA%\BrowserRouter`) est conservée.

**Pourquoi l'admin :** Windows 11 24H2+ n'affiche dans Paramètres > Applications par défaut que les navigateurs enregistrés au niveau machine. Sans droits admin, `build\install.ps1` (sans `-AllUsers`) fait une installation par utilisateur (`%LOCALAPPDATA%\Programs\BrowserRouter`, PATH utilisateur, clés HKCU). Elle fonctionne, mais BrowserRouter ne pourra pas être choisi dans Paramètres sur ces versions de Windows.

## Linux

Prérequis pour compiler : SDK .NET 8, `clang` et `zlib1g-dev` (Debian / Ubuntu ; Native AOT). L'exe fait 3,9 Mo et `--test` prend environ 3 ms (WSL 2, Debian).

```bash
git clone https://github.com/benizz0/BrowserRouter.git
cd BrowserRouter
build/install.sh                 # par utilisateur : ~/.local/bin, sans root
build/install.sh --all-users     # machine : /usr/local/bin (sudo)
```

1. **Installation :** `install.sh` publie l'exe en Native AOT (`linux-x64` ou `linux-arm64` ; `--binary <fichier>` reprend un exe déjà publié), le copie dans `~/.local/bin` (`--all-users` : `/usr/local/bin`), puis lance `browserrouter --register` (`--register --machine`). `--all-users` retire une éventuelle installation par utilisateur, dont le `.desktop` masquerait celui de la machine.
2. **Navigateur par défaut :** `install.sh` propose ensuite de choisir BrowserRouter, pour `http` et `https` seulement : `xdg-mime default browserrouter.desktop x-scheme-handler/http x-scheme-handler/https`. Après coup, `xdg-settings get default-web-browser` renvoie `browserrouter.desktop`. `xdg-settings set default-web-browser` n'est pas utilisé : il associerait aussi `text/html`, et les fichiers `.html` passeraient par le routeur. Les paramètres du bureau (GNOME, KDE : applications par défaut, navigateur web) font la même chose.
3. **Profils, règles, vérification :** comme sous Windows, `browserrouter --list-profiles firefox`, `--config`, `--test "<url>"`.

**Désinstallation :** `build/install.sh --uninstall` (`--all-users --uninstall` pour l'installation machine). Si BrowserRouter est le navigateur par défaut, le script propose un autre navigateur installé et retire `browserrouter.desktop` de `~/.config/mimeapps.list`. Le binaire, le `.desktop` et le menu contextuel sont supprimés ; la configuration (`~/.config/BrowserRouter`) est conservée.

**Sans installer :** `publish/aot-linux-x64/browserrouter --test "https://example.com"` (après `dotnet publish src/BrowserRouter/BrowserRouter.csproj -c Release -r linux-x64 -p:PublishAot=true -o publish/aot-linux-x64`).

- **Configuration :** `$XDG_CONFIG_HOME/BrowserRouter/config.json` (`~/.config/BrowserRouter/config.json` par défaut). Même format que sous Windows ; le modèle écrit au premier lancement a des exemples Linux (`"process": "code"`, chemins `/opt/...`).
- **Appelant :** lu dans `/proc/<pid>/stat` (PID parent) et `/proc/<pid>/exe` (chemin ; nom = fin du chemin, à défaut `/proc/<pid>/comm`). `process` et `ignoredParents` acceptent le nom de l'exécutable (`code`), son chemin complet (`/usr/share/code/code`) ou le nom de commande (`comm`) : un script lancé par son shebang, comme `xdg-open`, a pour image son interpréteur (`dash`) et `--test` l'affiche `dash[xdg-open]`.
- **`ignoredParents` par défaut :** `xdg-open`, `gio`, `gio-launch-desktop`, `kde-open`, `kde-open5`, `kioclient5`, `exo-open`, `sh`, `dash`, `bash` : un clic passe en général par application → `xdg-open` (script `sh`) → `gio` / `kde-open` / `exo-open` → `browserrouter`. La remontée va jusqu'à 6 parents.
- **Navigateurs :** `path` déclaré, puis `PATH` (`google-chrome`, `google-chrome-stable` ; `microsoft-edge`, `microsoft-edge-stable` ; `brave-browser`, `brave` ; `firefox`), puis `/opt/google/chrome/chrome`, `/opt/microsoft/msedge/msedge`, `/opt/brave.com/brave/brave`, `/usr/bin/firefox`, `/snap/bin/firefox`, puis les lanceurs Flatpak (`/var/lib/flatpak/exports/bin/<id>`, `~/.local/share/flatpak/exports/bin/<id>`). Seul un fichier exécutable compte (un lien cassé est ignoré). Le navigateur est lancé directement (jamais `xdg-open <url>`, qui reviendrait au routeur), sans attendre sa fin. Mêmes arguments que sous Windows.
- **Profils (`--list-profiles`) :** `~/.config/google-chrome`, `~/.config/microsoft-edge`, `~/.config/BraveSoftware/Brave-Browser` (Flatpak : `~/.var/app/<id>/config/…`) ; Firefox : `~/.mozilla/firefox`, sinon `~/.config/mozilla/firefox`, Snap (`~/snap/firefox/common/.mozilla/firefox`) ou Flatpak.
- **Enregistrement (`--register`) :** écrit `~/.local/share/applications/browserrouter.desktop` (`$XDG_DATA_HOME/applications`) ; `--register --machine` (root) : `/usr/local/share/applications/browserrouter.desktop`. Le fichier déclare seulement `x-scheme-handler/http` et `https` (`Exec=<chemin absolu>/browserrouter %u`), sans `DBusActivatable` : le routeur doit rester un enfant de l'appelant. `update-desktop-database` est lancé s'il est installé. `--register` ne change jamais le navigateur par défaut : il affiche la commande pour le faire. `--unregister [--machine]` supprime seulement ce fichier et indique comment choisir un autre navigateur s'il le faut.
- **Commandes :** `--test`, `--list-profiles`, `--set-app`, `--register` et `--help` écrivent sur stdout / stderr. `--config` ouvre le fichier avec `xdg-open config.json` (un fichier, pas une URL). Le menu moderne (`--add-modern-context-menu`) répond « Windows seulement ».
- **`--set-app` :** accepte un fichier exécutable (un lien vers un binaire est remplacé par sa cible, dont le nom est celui du processus) ou un lanceur `.desktop`. Pour un `.desktop`, le programme est le premier mot de sa clé `Exec` (après un éventuel `env VAR=valeur`), cherché dans `PATH` s'il est donné sans chemin ; la règle retient son nom. Un lanceur Flatpak (`flatpak run …`, `X-Flatpak`) ou Snap (`/snap/bin/…`) est refusé : l'appelant de ces applications est perdu ([limites](#limites-connues)), une règle `process` ne s'appliquerait jamais. Un lanceur qui passe par `sh -c` est refusé aussi (`sh` est ignoré dans la chaîne des parents).
- **Menu contextuel (`--add-context-menu`) :** écrit le menu de chaque gestionnaire de fichiers trouvé dans `PATH`, mêmes entrées que sous Windows. Pas de menu commun aux bureaux Linux : un format par gestionnaire.
  - **Dolphin (KDE) :** `~/.local/share/kio/servicemenus/browserrouter.desktop` (exécutable, exigé par KDE), sur les exécutables, scripts et `.desktop`. Un seul sous-menu BrowserRouter, entrées « Chrome : Profile 2 (Travail) », séparées par navigateur (pas de sous-menu imbriqué).
  - **Nautilus (GNOME) :** scripts dans `~/.local/share/nautilus/scripts/BrowserRouter/<Navigateur>/<entrée>`, sous **Scripts > BrowserRouter** du clic droit, sur tout fichier. Ordre alphabétique (imposé par Nautilus).
  - Pas de coche de la cible actuelle (il faudrait une extension `nautilus-python` ou un plugin KDE). Nemo et Thunar ne sont pas pris en charge : Thunar range ses actions dans `~/.config/Thunar/uca.xml`, un fichier de l'utilisateur que BrowserRouter ne réécrit pas.
  - Chaque fichier porte une ligne de commentaire `# browserrouter --add-context-menu` : `--remove-context-menu`, `--unregister` et `install.sh --uninstall` suppriment seulement les fichiers qui la portent, puis les dossiers du menu restés vides. Un nom de profil avec un caractère de contrôle n'est pas proposé ; `%` est doublé dans `Exec`, et chaque argument d'un script est entre apostrophes.
  - Le menu est figé à sa création : après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'exécutable, relancer `--add-context-menu`. `install.sh --all-users` le recrée s'il remplace une installation par utilisateur.
  - Un refus de `--set-app` (lanceur Flatpak…) s'affiche sur stderr, invisible depuis le menu : vérifier avec `browserrouter --set-app "<fichier>" <navigateur>` dans un terminal.

## macOS

macOS 12 ou plus récent, Apple Silicon ou Intel (les tests automatiques tournent sur les deux). Prérequis pour compiler : SDK .NET 8 et outils de ligne de commande Xcode (`xcode-select --install`).

```bash
git clone https://github.com/benizz0/BrowserRouter.git
cd BrowserRouter
build/install.sh                 # par utilisateur : ~/Applications
build/install.sh --all-users     # pour tous : /Applications (sudo pour la copie)
```

1. **Installation :** `install.sh` publie l'exe en Native AOT (`osx-arm64` ou `osx-x64` ; `--binary <fichier>` reprend un exe déjà publié), assemble `BrowserRouter.app`, la signe ad hoc et la copie. La commande `browserrouter` est un lien vers l'exe de l'application, dans `~/.local/bin` (`--all-users` : `/usr/local/bin`).
2. **Navigateur par défaut :** après confirmation, `install.sh` lance `browserrouter --register`, qui demande à macOS de choisir BrowserRouter. **macOS affiche sa propre fenêtre de confirmation** : c'est là que le choix se fait, pour `http` et `https`. Dans nos essais, l'application n'apparaissait pas dans la liste de Réglages Système > Bureau et Dock : passer par `--register`.
3. **Sans Chrome sur ce Mac :** les liens sans règle s'ouvrent dans Edge, Brave ou Firefox, sans profil ; choisir le navigateur et le profil dans `default` (`browserrouter --config`). Avec Safari seul, qui n'est pas pris en charge, BrowserRouter ne pourrait ouvrir aucun lien : `--register` s'arrête sans rien demander à macOS.
4. **Profils, règles, vérification :** `browserrouter --list-profiles firefox`, `--config`, `--test "<url>"` dans un terminal.

**Désinstallation :** `build/install.sh --uninstall` (`--all-users --uninstall`). L'application, le lien et l'enregistrement sont retirés ; choisir ensuite un autre navigateur dans la page de Réglages ouverte. macOS retient sinon le choix de BrowserRouter : une réinstallation le remet aussitôt par défaut, sans confirmation, même avec `--no-default`. La configuration est conservée.

- **Pas de notarisation :** l'application est faite pour le Mac qui l'a construite. Copiée sur un autre Mac, Gatekeeper la bloque.
- **Configuration :** `~/Library/Application Support/BrowserRouter/config.json`, même format que sous Windows, avec un modèle aux exemples macOS.
- **Réception d'un lien :** macOS ne passe pas l'URL en argument. Il lance l'application, puis lui envoie un Apple Event. BrowserRouter ouvre le lien et quitte une demi-seconde après le dernier : rien ne reste en mémoire, ni icône dans le Dock.
- **Appelant :** l'application qui a envoyé l'Apple Event, puis ses parents (6 au plus) si c'est un intermédiaire. `process` accepte le nom de l'application (`Slack`, `Visual Studio Code`), son identifiant (`com.tinyspeck.slackmacgap`), le nom de son exécutable, ou un chemin complet (`/Applications/Slack.app`). `ignoredParents` par défaut : `open`, `sh`, `bash`, `zsh`, `login`.
- **Navigateurs :** `path` déclaré (l'exécutable dans le `.app`, par exemple `/Applications/Vivaldi.app/Contents/MacOS/Vivaldi`), puis `/Applications`, `~/Applications`, puis LaunchServices. Chrome, Edge, Brave et Firefox sont connus d'office. Safari n'est pas pris en charge : il n'a ni profil ni navigation privée en ligne de commande.
- **`--register` / `--unregister` :** pour le compte courant ; `--machine` n'existe pas sous macOS. À relancer après un déplacement de l'application.
- **`--set-app` :** accepte un `.app` ou un fichier exécutable. Une nouvelle règle retient le nom de l'exécutable, lu dans `Info.plist`. Plusieurs applications Electron partagent le nom `Electron` : écrire alors soi-même le nom de l'application dans `process`, `--set-app` mettra cette règle à jour.
- **Menu contextuel (`--add-context-menu`) :** clic droit sur une ou plusieurs applications dans le Finder, puis **Actions rapides > BrowserRouter** (ou, application sélectionnée, menu **Finder > Services > BrowserRouter**). macOS n'accepte pas de sous-menu : une liste s'ouvre avec les mêmes entrées que sous Windows (« Chrome : Profile 2 (Travail) », « Aucune règle »…).
  - Un seul élément écrit : le service Automator `~/Library/Services/BrowserRouter.workflow`. `--remove-context-menu`, `--unregister` et `install.sh --uninstall` ne suppriment que lui ; un workflow du même nom qui n'est pas à BrowserRouter n'est ni remplacé ni supprimé.
  - Si l'entrée n'apparaît pas : menu Finder > Services > Réglages Services, et cocher BrowserRouter.
  - La liste est figée à sa création : après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'application, relancer `--add-context-menu`. `install.sh --all-users` la recrée s'il remplace une installation par utilisateur.
  - Un refus de `--set-app` (application sans exécutable, `config.json` illisible) s'affiche dans une alerte. Pas de coche sur la cible actuelle : il faudrait une extension Finder signée avec un compte Apple Developer.

## Configuration

`%APPDATA%\BrowserRouter\config.json` (Linux : [`~/.config/BrowserRouter/config.json`](#linux) ; macOS : [`~/Library/Application Support/BrowserRouter/config.json`](#macos)). Les commentaires `//` et les virgules finales sont acceptés :

```jsonc
{
  // Navigateurs : chrome, edge, brave et firefox sont connus d'office, avec un chemin détecté
  // automatiquement. N'en déclarer un que pour changer son chemin, ou pour en ajouter un autre.
  "browsers": {
    "firefox": { "type": "firefox", "path": "D:\\Apps\\Mozilla Firefox\\firefox.exe" },
    "vivaldi": { "type": "chrome", "path": "C:\\Program Files\\Vivaldi\\Application\\vivaldi.exe" }
  },

  // Cible quand aucune règle ne correspond. Chaque champ est facultatif.
  "default": { "browser": "chrome", "profile": "Default" },

  // Processus intermédiaires sautés en remontant les parents.
  "ignoredParents": ["cmd.exe", "rundll32.exe", "explorer.exe"],

  // Conditions : "process" et/ou "urlContains" (au moins une).
  // Cible : "browser", "profile", "incognito", toutes facultatives.
  "rules": [
    { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 5" },
    { "process": "Postman.exe", "profile": "Profile 2" },
    { "process": "Code.exe", "profile": "Profile 3" },
    { "process": "Teams.exe", "browser": "edge", "profile": "Default" },
    { "urlContains": "intranet.example.com", "browser": "edge" },
    { "urlContains": "banque.example.com", "browser": "firefox", "incognito": true },
    { "urlContains": "jira.example.com", "browser": "firefox", "profile": "travail" },
    { "urlContains": "login.microsoftonline.com", "profile": "Profile 4" }
  ]
}
```

### Cible d'une règle et cible par défaut

Une règle et `default` ont les mêmes champs de cible, **tous facultatifs** :

| Champ | Absent | Valeur |
|---|---|---|
| `browser` | règle : navigateur de `default` ; `default` : `chrome` | `chrome`, `edge`, `brave`, `firefox`, ou un nom déclaré dans `browsers` |
| `profile` | le navigateur ouvre son **dernier profil utilisé** (pas d'héritage de `default`, car les noms de profils diffèrent d'un navigateur à l'autre) | voir ci-dessous |
| `incognito` | `false` | `true` = navigation privée |

**Valeur de `profile` :**
- **Chrome, Edge, Brave :** le **nom du dossier** du profil, pas son nom affiché. Pour le trouver : `browserrouter --list-profiles chrome` (ou `edge`, `brave`), ou `chrome://version` (`edge://version`, `brave://version`) dans le profil voulu, dernier dossier de « Chemin d'accès au profil ». Par exemple, `…\User Data\Profile 2` donne `"Profile 2"`.
- **Firefox :** le **nom** du profil (`about:profiles`, ou `browserrouter --list-profiles firefox`).

**Navigation privée selon le navigateur :** Chrome et Brave `--incognito`, Edge `--inprivate`, Firefox `-private-window`. Si une stratégie d'entreprise la désactive (par exemple `IncognitoModeAvailability`), le navigateur ouvre une fenêtre normale.

**Ancien format :** `chromePath` et `defaultProfile` restent acceptés. `defaultProfile` n'est utilisé que si `default` est absent.

### Autres réglages

- **Appelant :** le routeur remonte jusqu'à 4 parents (6 sous Linux et macOS), du plus proche au plus lointain. L'appelant est le premier qui ne figure pas dans `ignoredParents`. Exemple : dans `Postman.exe → cmd.exe → browserrouter.exe`, l'appelant est `Postman.exe`.
- **`ignoredParents` :** processus intermédiaires à sauter, avec la même syntaxe que `process`. Si la clé est absente, la liste par défaut est `cmd.exe`, `rundll32.exe`, `explorer.exe` ([Linux](#linux), [macOS](#macos) : voir ci-dessus). Si une app passe par un helper (`node.exe`, `python.exe`…), ajouter ce helper ici. `[]` désactive la liste.
- **Priorité :** la première règle qui correspond l'emporte, dans l'ordre du fichier.
- **`process` :** nom d'exe (`Postman.exe` ou `Postman`) ou chemin complet, insensible à la casse ([macOS](#macos) : aussi nom ou identifiant de l'application). Comparé à l'appelant uniquement.
- **`urlContains` :** sous-chaîne de l'URL complète, insensible à la casse. Une règle `urlContains` seule s'applique quel que soit l'appelant.
- **`process` + `urlContains` dans une même règle :** les deux doivent correspondre. Une règle sans aucune des deux conditions est ignorée.
- **Aucune règle ne correspond :** cible `default`.
- **Navigateur inconnu dans une règle :** repli sur la cible `default`. `browserrouter --test` le signale.
- **Navigateur absent ou qui ne démarre pas :** repli sur le navigateur de `default`, puis Chrome, puis le premier navigateur installé (Edge, Brave, Firefox, puis ceux de `browsers`), sans profil ni navigation privée. `--test` affiche ce repli.
- **Chemin des navigateurs :** `path` s'il existe. Sinon, le chemin enregistré par l'installeur du navigateur (`App Paths`), puis Program Files et `%LOCALAPPDATA%` (Linux : `PATH`, `/opt`, Flatpak ; macOS : dossiers Applications, LaunchServices).
- **Lien non `http(s)` :** il s'ouvre dans le navigateur par défaut, sans profil ni navigation privée. Firefox n'a pas d'équivalent de `--single-argument` : seules les URL `http(s)` lui sont transmises.
- **Éditeur :** les éditeurs en mode JSON strict signalent les commentaires comme des erreurs. Le fichier reste valide pour BrowserRouter. Dans VS Code : `"files.associations": { "**/BrowserRouter/config.json": "jsonc" }`.

## Commandes

| Commande | Effet |
|---|---|
| `browserrouter "<url>"` | routage normal (c'est ce que Windows appelle à chaque clic) |
| `--register [--machine]` | enregistre BrowserRouter comme navigateur pour `http`/`https` : ProgID `BrowserRouterURL`, `Software\Clients\StartMenuInternet\BrowserRouter`, `RegisteredApplications`. Dans HKCU par défaut, dans HKLM avec `--machine` (administrateur). Ouvre ensuite les paramètres si BrowserRouter n'est pas encore le navigateur par défaut. Linux : fichier `browserrouter.desktop` ([voir Linux](#linux)). macOS : demande de confirmation du système ([voir macOS](#macos)) |
| `--unregister [--machine]` | supprime uniquement ces clés, dans la même ruche (Linux : ce fichier ; macOS : l'enregistrement de l'application) |
| `--list-profiles [<navigateur>\|<chemin>]` | profils d'un navigateur : `chrome`, `edge` ou `brave` (dossier, nom affiché, email, lus dans `Local State`), ou `firefox` (nom et dossier, lus dans `profiles.ini`). Sans argument : le navigateur de `default`. Accepte aussi un dossier `User Data`, un fichier `Local State` ou un fichier `profiles.ini` |
| `--config` | ouvre `config.json` avec l'application associée aux `.json` (« Ouvrir avec » sinon ; Linux : `xdg-open` ; macOS : éditeur de texte par défaut). Crée le modèle commenté s'il manque et indique si le JSON est valide |
| `--set-app "<exe\|lnk>" <navigateur> [--profile <p>] [--incognito]` | crée ou modifie la règle de cette application : la première règle `process` qui lui correspond **sans** `urlContains` est mise à jour sur place, sinon `{ "process": "App.exe", ... }` est ajoutée à la fin de `rules`. Accepte un `.exe` ou un raccourci `.lnk` vers un `.exe` (Linux : un fichier exécutable ou un lanceur `.desktop`, [voir Linux](#linux) ; macOS : un `.app`). Seul le texte de la règle change : commentaires, mise en forme et autres règles sont conservés, et l'écriture est atomique. Rien n'est affiché en cas de succès |
| `--set-app "<exe\|lnk>" --none` | supprime cette règle. Les règles `process` + `urlContains` ne sont jamais touchées |
| `--add-context-menu` | crée ou rafraîchit le menu « BrowserRouter » du clic droit sur les `.exe` et `.lnk` (HKCU, sans admin). Voir [Menu contextuel](#menu-contextuel). Linux : Dolphin et Nautilus ([voir Linux](#linux)). macOS : action rapide du Finder ([voir macOS](#macos)) |
| `--remove-context-menu` | supprime ce menu. `--unregister` le supprime aussi |
| `--add-modern-context-menu` | crée ou rafraîchit la liste du menu moderne de Windows 11 (HKCU). Voir [Menu contextuel moderne](#menu-contextuel-moderne-windows-11) |
| `--remove-modern-context-menu` | supprime cette liste : le menu n'apparaît plus. `--unregister` la supprime aussi |
| `--test "<url>"` | affiche les parents (ignorés, appelant), la règle, le navigateur, le profil, la navigation privée et la commande exacte, sans lancer le navigateur |
| `--help` | aide |

`browserrouter.exe` n'a pas de fenêtre console (`WinExe`). Depuis PowerShell, ajouter `| Out-Host` pour attendre la fin et récupérer la sortie. Une sortie redirigée est écrite en UTF-8. Lancée par double-clic, une commande affiche son résultat dans une boîte de dialogue.

### Menu contextuel

```powershell
browserrouter --add-context-menu
```

Clic droit sur un `.exe` ou un raccourci `.lnk` (Windows 11 : « Afficher d'autres options », menu normal sur Windows 10) :

```
BrowserRouter  >
  Chrome   >   Dernier profil utilisé
               Incognito
               Default (Personne 1)
               Profile 2 (Travail)
  Edge     >   Dernier profil utilisé
               InPrivate
               ...
  Firefox  >   Dernier profil utilisé
               Navigation privée
               perso (par défaut)
  ──────────
  Aucune règle (cible par défaut)
```

Chaque entrée lance `browserrouter --set-app "<fichier cliqué>" <navigateur> [--profile "<p>"] [--incognito]`, ou `--none` pour « Aucune règle ». Le menu liste les navigateurs intégrés trouvés sur la machine et ceux déclarés dans `browsers`, avec les profils que donne `--list-profiles`.

- Menu statique écrit dans le registre (`HKCU\Software\Classes\exefile\shell\BrowserRouter`, idem `lnkfile`, sous-menus sous `HKCU\Software\Classes\BrowserRouter.ContextMenu`) : ni COM, ni package, ni admin.
- Il est figé à sa création : après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'exe, relancer `--add-context-menu`.
- Un nom de profil contenant `%` ou un caractère de contrôle n'est pas proposé (le shell interprète `%`). Les autres caractères, guillemets compris, sont échappés.
- `--remove-context-menu` et `--unregister` suppriment seulement ces clés.

### Menu contextuel moderne (Windows 11)

```powershell
build\install.ps1 -AllUsers -ModernContextMenu
```

Entrée « BrowserRouter » au premier niveau du menu contextuel de Windows 11 (sans « Afficher d'autres options »), sur les `.exe` et `.lnk`. La cible actuelle de l'application est cochée :

```
BrowserRouter  >
  Chrome · Dernier profil utilisé
  Chrome · Incognito
✓ Chrome · Profile 2 (Travail)
  Edge · Dernier profil utilisé
  Edge · InPrivate
  Aucune règle (cible par défaut)
```

- **Une liste à plat :** Windows n'accepte qu'un niveau de sous-menu dans ce menu.
- **Icônes :** chaque entrée prend l'icône de l'exe de son navigateur (`<chemin>,0`).
- **Pas de séparateur :** le menu moderne ignore les séparateurs (entrée `ECF_ISSEPARATOR` comme drapeau `ECF_SEPARATORBEFORE`) ; le préfixe « Navigateur · » distingue les groupes. Le drapeau reste posé sur la première entrée de chaque navigateur : « Afficher d'autres options » l'affiche.
- **Composants :** `BrowserRouter.Shell.dll`, DLL COM (`IExplorerCommand`, Native AOT) chargée par l'Explorateur, et `BrowserRouter.Shell.msix`, package d'identité (« sparse package ») qui la déclare. `build\publish.ps1 -ModernContextMenu` les produit (outils C++ de Visual Studio et SDK Windows pour `MakeAppx.exe`).
- **Installation :** `install.ps1 -AllUsers -ModernContextMenu` copie ces fichiers à côté de l'exe, enregistre le package (`Add-AppxPackage -AllowUnsigned -ExternalLocation`, partie administrateur) puis lance `browserrouter --add-modern-context-menu`. `install.ps1 -AllUsers -Uninstall` retire le package.
- **Package non signé :** Windows 11 l'accepte en administrateur, pour tous les utilisateurs (`Publisher` avec l'OID « unsigned »). Microsoft réserve ce mode aux tests ; une signature sera nécessaire pour une diffusion large.
- **Liste :** `--add-modern-context-menu` écrit navigateurs et profils dans `HKCU\Software\BrowserRouter\ContextMenu` (pas dans un fichier). À chaque ouverture du menu, la DLL relit cette liste et `config.json` pour cocher la règle de l'application, celle que `--set-app` modifie. Après l'ajout d'un profil ou d'un navigateur, relancer `--add-modern-context-menu`.
- **Clic :** la DLL lance `browserrouter --set-app` avec les arguments séparés (`ArgumentList`). Elle n'écrit rien elle-même et ne fait aucun accès réseau.
- **Mise à jour :** la DLL reste chargée dans `explorer.exe` ; `install.ps1` renomme l'ancienne et la supprime au prochain redémarrage.

## Vie privée

BrowserRouter n'écrit **rien** sur disque à chaque clic : pas de log, pas d'historique des URL ni des applications utilisées, pas de télémétrie. Le seul fichier qu'il crée est `config.json`, et il ne fait aucun accès réseau.

Pour comprendre pourquoi un lien part dans tel profil, utiliser `browserrouter --test "<url>"`. La décision est rejouée à la demande, affichée dans la console et jamais enregistrée.

Les premières versions écrivaient `router.log` dans `%APPDATA%\BrowserRouter`. S'il existe encore, ce fichier peut être supprimé.

## Développement

```powershell
dotnet build BrowserRouter.sln
dotnet test BrowserRouter.sln
build\publish.ps1                                   # Native AOT -> publish\aot\browserrouter.exe
simulation\New-Sandbox.ps1 -Template Basic -Build -Launch   # tests de bout en bout (Windows Sandbox)
simulation\New-Sandbox.ps1 -Template Modern -Build -Launch  # menu contextuel moderne (package + DLL)
simulation/linux/e2e.sh                                     # Linux : install.sh, xdg-open, menu contextuel, désinstallation (bash)
```

Sous macOS, `simulation/macos/e2e.sh` ne tourne qu'en CI : il change la configuration et le navigateur par défaut du compte.

- **Tests :** unitaires xUnit, plus des tests d'intégration Win32 (chaîne des parents, registre dans une clé de test isolée) Linux (`/proc`, droits d'exécution) et macOS (libproc, bundles). `[WindowsFact]` / `[LinuxFact]` / `[MacFact]` ignorent un test sur les autres OS.
- **Simulation :** Windows Sandbox jetable, sans toucher à la machine hôte. Le scénario `Basic` (hors ligne, faux Chrome) vérifie le routage de bout en bout, l'injection de flags et l'absence de fichier écrit. Le scénario `Chrome` installe un vrai Chrome pour des tests manuels. Le scénario `Modern` installe le menu contextuel moderne et vérifie la coche et `--set-app` dans le menu construit par le shell. Sous Linux, `simulation/linux/e2e.sh` joue l'équivalent de `Basic` dans un compte jetable : `install.sh`, clics par `xdg-open` et `gio` vers de faux navigateurs, menu contextuel (fichiers Dolphin et Nautilus, script lancé sur un `.desktop`), désinstallation. Détails : [simulation/README.md](simulation/README.md).
- **Intégration continue :** [GitHub Actions](.github/workflows/ci.yml), sur Windows, Linux (Ubuntu) et macOS, à chaque push sur `main` et pour chaque PR vers `main`. Build Release sans aucun avertissement accepté (`-warnaserror`), tests unitaires et d'intégration, résultats `.trx` en artefact, et tests de bout en bout Linux et macOS (`e2e.sh`, par utilisateur puis `--all-users`). La CI est réservée aux tests : la publication se fait en local avec `build\publish.ps1` ou `build/install.sh`.
- **Guide pour agents de code :** [AGENTS.md](AGENTS.md) (contraintes et invariants de sécurité).

### Variantes de publication

| Variante | Contenu | Taille | Démarrage (médiane) |
|---|---|---|---|
| `single` | self-contained single-file, JIT | 64 Mo | 81 ms |
| `single-r2r` | + ReadyToRun | 73 Mo | 77 ms |
| `single-r2r-trim` | + trimming | 16,5 Mo | 63 ms |
| **`aot`** (défaut) | Native AOT | **3 Mo** | **32 ms** |

Les temps sont ceux de `browserrouter --test <url>`, soit le travail d'un clic sans lancer le navigateur, mesurés de la création du processus à sa fin (i5-1335U, Windows 11). Méthode et résultats : [docs/benchmark.md](docs/benchmark.md). Sans les outils C++ : `build\publish.ps1 -Variant single-r2r-trim`.

- **ReadyToRun seul** n'apporte presque rien : le framework .NET est déjà précompilé.
- **Le trimming** gagne environ 15 ms.
- **Native AOT** divise le temps par 2,5. Le code s'y prête, car il n'utilise pas de réflexion : JSON source-generated et P/Invoke via `LibraryImport`. `IsAotCompatible` garde le build à 0 avertissement trim/AOT.

### Structure

```
src/BrowserRouter/        browserrouter.exe (WinExe, net8.0 ; code Windows dans *.Windows.cs et classes [SupportedOSPlatform("windows")], Linux dans *.Linux.cs, macOS dans *.MacOS.cs)
  Program.cs              point d'entrée : commande ou routage
  Commands                --register, --unregister, --list-profiles, --config, --set-app, --add-[modern-]context-menu, --test, --help
  AppRuleEditor           --set-app : modifie une règle dans le texte de config.json (commentaires conservés)
  ContextMenu             --add-context-menu : menu en cascade statique du clic droit (.exe, .lnk)
  ModernContextMenu       --add-modern-context-menu : liste du menu moderne (HKCU), coche, arguments de --set-app
  ShellLink               cible d'un raccourci .lnk (format MS-SHLLINK, sans COM)
  ConsoleOutput           sortie des commandes (pipe, console parente ou boîte de dialogue ; stdout/stderr hors Windows)
  PlatformPaths           emplacements propres à l'OS : dossier de config, navigateurs (App Paths, Program Files ; PATH, /opt, Flatpak ; .app), profils
  Registration            clés HKCU / HKLM, lecture seule du choix par défaut
  DesktopEntry            Linux : browserrouter.desktop de --register (contenu, ligne Exec, écriture, suppression) ; Exec d'un lanceur pour --set-app
  AppBundle               macOS : BrowserRouter.app et LaunchServices (--register), Info.plist des autres applications
  UrlEventLoop            macOS : réception des liens par Apple Event
  FileManagerMenu         Linux : --add-context-menu, service menu Dolphin et scripts Nautilus
  FinderAction            macOS : --add-context-menu, action rapide du Finder (modèles FinderAction.Info.plist et FinderAction.document.wflow embarqués)
  ChromeProfiles          lecture de Local State
  ParentProcessResolver   chaîne des parents (NtQueryInformationProcess, repli Toolhelp32 ; Linux : /proc ; macOS : expéditeur de l'Apple Event, libproc)
  RuleEngine              appelant (ignoredParents) + choix du profil
  Browsers                navigateurs connus/déclarés, chemins, ligne de commande par type, replis
  ChromeLauncher          ligne de commande Chrome / Edge (--single-argument)
  FirefoxProfiles         lecture de profiles.ini
  Config                  chargement de config.json + System.Text.Json source-generated
  config.template.json    modèle commenté écrit au premier lancement (ressource embarquée ; Linux, macOS : config.template.linux.json, config.template.macos.json)
  NativeMethods           P/Invoke (LibraryImport)
src/BrowserRouter.Shell/  BrowserRouter.Shell.dll : DLL COM du menu moderne (IExplorerCommand, Native AOT)
  AppxManifest.xml        package d'identité (sparse package) : menu des .exe / .lnk + serveur COM
tests/BrowserRouter.Tests xUnit
build/                    publish.ps1, benchmark.ps1, install.ps1, make-icon.ps1 ; install.sh (Linux, macOS), install-macos.sh, macos/Info.plist
docs/benchmark.md         dernières mesures
simulation/               Windows Sandbox : templates .wsb, scripts, scénarios, SimHelper ; linux/e2e.sh, macos/e2e.sh (bout en bout)
```

## Choix techniques

- **Processus élevés :** `QueryFullProcessImageName` avec `PROCESS_QUERY_LIMITED_INFORMATION` suffit pour lire leur chemin.
- **PID recyclés :** un « parent » qui a démarré après l'enfant est ignoré.
- **`--single-argument` :** comme le handler officiel de Chrome, tout ce qui suit est traité comme une URL et jamais comme un flag. Une « URL » `--disable-web-security` ne peut donc pas injecter d'option.
- **Jamais de `ShellExecute` sur l'URL :** BrowserRouter étant le navigateur par défaut, il se relancerait lui-même en boucle.
- **Windows 11 25H2 :** le choix du navigateur par défaut est stocké dans `UserChoiceLatest`. BrowserRouter le lit, en lecture seule, pour ses messages.

## Limites connues

- **Firefox et profils :** `-P <profil>` ouvre une autre instance si ce profil n'est pas déjà lancé. Avec un profil verrouillé, Firefox peut afficher son gestionnaire de profils.
- **WAM / WebView2 :** les apps qui s'authentifient via Web Account Manager (Office, Teams, comptes Microsoft intégrés) ou une WebView2 embarquée n'ouvrent pas de navigateur : il n'y a rien à router.
- **Apps UWP / packagées :** le lien passe par un broker système. Le parent vu est alors `svchost.exe`, `RuntimeBroker.exe` ou `explorer.exe`, pas l'app. Une règle `urlContains` reste possible.
- **Parent déjà terminé :** si un intermédiaire (`cmd.exe /c start …`) s'est fermé avant la lecture, la chaîne s'arrête là. Le routeur retombe alors sur `urlContains` ou sur `defaultProfile`.
- **Lancement indirect :** si l'app délègue l'ouverture à un processus déjà lancé (`explorer.exe`, service de mise à jour), le vrai appelant est invisible.
- **Windows 11 24H2+ :** un navigateur enregistré seulement dans HKCU n'apparaît pas dans Paramètres > Applications par défaut, même si le shell le reconnaît. D'où `install.ps1 -AllUsers`. Même constat ailleurs : [LibrePhotos #3070](https://github.com/LibrePhotos/librephotos/pull/3070).

- **Linux, Flatpak et Snap :** ces applications ouvrent les liens par `xdg-desktop-portal` ou `snapd`. L'appelant réel est perdu : seules les règles `urlContains` s'appliquent à elles.
- **Linux, GNOME et `gio` :** sous GNOME, `xdg-open` passe par `gio open`, et GLib lance le `.desktop` par un double fork : `browserrouter` est aussitôt rattaché à `systemd --user` (ou `init`), l'appelant est toujours perdu. Une application GTK qui ouvre le lien elle-même (même code GLib) est a priori dans le même cas. Seules les règles `urlContains` et la cible par défaut s'appliquent alors. Le `xdg-open` générique (sans bureau détecté) lance la ligne `Exec` lui-même et garde la chaîne.
- **Linux, KDE (`kde-open`) :** avec Plasma 6, KDE confie le lancement à `systemd --user` : l'appelant est perdu, comme sous GNOME, et seules les règles `urlContains` et la cible par défaut s'appliquent. Avec Plasma 5, `kde-open5` lance `browserrouter` lui-même, mais se ferme aussitôt : l'appelant est retrouvé la plupart du temps, sans garantie. Vérifié avec les outils de KDE et une session `systemd --user`, sans bureau Plasma complet.
- **Linux, intermédiaire déjà terminé :** si `xdg-open` ou un autre intermédiaire se ferme avant la lecture de `/proc`, le noyau rattache `browserrouter` à `systemd --user` ou à `init` : l'appelant est perdu pour ce clic.
- **Linux, chemin avec espaces :** le `xdg-open` générique découpe la ligne `Exec` aux espaces, sans tenir compte des guillemets. Installer `browserrouter` dans un dossier sans espace (`~/.local/bin`, `/usr/local/bin`).
- **Linux, applications interprétées :** une application en Python, Java… a pour nom celui de l'interpréteur (`python3`, `java`). Utiliser une règle `urlContains`, ou le chemin complet si l'interpréteur lui est propre.

- **macOS, commande `open` :** `open <url>` se termine dès le lien envoyé, souvent avant que BrowserRouter ait démarré : l'appelant est perdu, seules les règles `urlContains` et la cible par défaut s'appliquent. Une application qui reste ouverte est reconnue.
- **macOS, applications vérifiées :** l'appelant a été vérifié avec Terminal, Aperçu et des applications de test, pas avec Slack, Mail, Teams ou Messages.

- **Menu contextuel classique sans case cochée :** une entrée statique est la même pour tous les `.exe`, elle ne peut pas montrer la cible actuelle d'une application. Le menu moderne (Windows 11) la coche ; sinon `browserrouter --test` ou `config.json` la donnent.

## Licence

[MIT](LICENSE) © 2026 benizz0
