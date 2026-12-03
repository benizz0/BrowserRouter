# Simulation — Windows Sandbox

Environnement jetable pour tester BrowserRouter sans toucher au poste : pas de config modifiée sur l'hôte, pas de navigateur par défaut changé.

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
