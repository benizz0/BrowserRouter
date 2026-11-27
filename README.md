# BrowserRouter

Handler `http`/`https` pour Windows qui ouvre chaque lien dans le **bon profil Chrome selon l'application qui l'a demandé**.

Cas typique : Postman, VS Code ou un autre outil lance son flux OAuth via `ShellExecute`. Le lien part vers le navigateur par défaut, et Chrome l'ouvre dans le dernier profil utilisé, rarement le bon. BrowserRouter s'enregistre comme navigateur par défaut, identifie le processus appelant, puis relance Chrome avec le bon `--profile-directory`.

```
Postman.exe ──ShellExecute──▶ router.exe "https://…" ──▶ chrome.exe --profile-directory="Profile 2" --single-argument "https://…"
```

## État d'avancement

| Étape | Contenu | État |
|---|---|---|
| 1. MVP | parent direct, règle `process`, lancement de Chrome, log | ✅ |
| 2. Chaîne | remontée des parents (4 niveaux), `ignoredParents`, `urlContains` | ✅ |
| 3. Commandes | `--register` / `--unregister`, `--list-profiles`, `--test` | ✅ |
| 4. Finition | publish single-file + test ReadyToRun, README final | en partie (tests, simulation) |

## Build et tests

Prérequis : SDK .NET 8 ou plus récent, Windows.

```powershell
dotnet build BrowserRouter.sln
dotnet test BrowserRouter.sln
```

Publication self-contained en un seul fichier :

```powershell
dotnet publish src/BrowserRouter/BrowserRouter.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Installation

1. Copier `router.exe` à son emplacement définitif. Le chemin est inscrit dans le registre ; après un déplacement, relancer `--register`.
2. Enregistrer BrowserRouter comme navigateur (HKCU, sans droits admin) :
   ```powershell
   router.exe --register
   ```
   La page **Paramètres > Applications par défaut > BrowserRouter** s'ouvre. Y choisir BrowserRouter pour **HTTP** et **HTTPS**. Cette étape est forcément manuelle : Windows protège ce choix par un hash (`UserChoice`), et BrowserRouter ne le contourne pas.
3. Lister les profils Chrome pour écrire les règles :
   ```powershell
   router.exe --list-profiles
   ```
4. Éditer `%APPDATA%\BrowserRouter\config.json`. Il est créé au premier lancement, avec un modèle sans règle.
5. Vérifier une décision sans ouvrir Chrome :
   ```powershell
   router.exe --test "https://login.microsoftonline.com/" | Out-Host
   ```

Désinstallation : choisir un autre navigateur par défaut, puis lancer `router.exe --unregister`. Si BrowserRouter est encore le navigateur par défaut à ce moment-là, la commande le signale et rouvre les paramètres.

## Commandes

| Commande | Effet |
|---|---|
| `router.exe "<url>"` | routage normal (c'est ce que Windows appelle à chaque clic) |
| `--register` | crée le ProgID `BrowserRouterURL`, `Software\Clients\StartMenuInternet\BrowserRouter` (Capabilities, URLAssociations http/https) et l'entrée `RegisteredApplications`, puis ouvre les paramètres |
| `--unregister` | supprime uniquement ces clés |
| `--list-profiles [<chemin>]` | lit `profile.info_cache` dans `Local State` : dossier, nom affiché, email. `<chemin>` (facultatif) : un dossier `User Data` ou un fichier `Local State` |
| `--test "<url>"` | affiche la chaîne des parents (ignorés, appelant), la règle, le profil et la commande Chrome, sans lancer Chrome ni écrire de log |
| `--help` | aide |

`router.exe` n'a pas de fenêtre console (`WinExe`) :

- **Lancé depuis un terminal :** la sortie s'affiche dans ce terminal, mais le shell n'attend pas la fin et réaffiche son prompt avant le texte. Ajouter `| Out-Host` pour que PowerShell attende.
- **Sortie redirigée (pipe ou fichier) :** écrite en UTF-8.
- **Double-clic sur un raccourci :** le résultat s'affiche dans une boîte de dialogue.

## Configuration

`%APPDATA%\BrowserRouter\config.json` :

```json
{
  "chromePath": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
  "defaultProfile": "Default",
  "ignoredParents": ["cmd.exe", "rundll32.exe", "explorer.exe"],
  "rules": [
    { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 5" },
    { "process": "Postman.exe", "profile": "Profile 2" },
    { "process": "Code.exe", "profile": "Profile 3" },
    { "urlContains": "login.microsoftonline.com", "profile": "Profile 4" },
    { "process": "C:\\Tools\\MyApp\\MyApp.exe", "profile": "Profile 6" }
  ]
}
```

- **Appelant :** le routeur remonte jusqu'à 4 parents (du plus proche au plus lointain). L'appelant est le premier qui ne figure pas dans `ignoredParents`. Exemple : dans `Postman.exe → cmd.exe → router.exe`, l'appelant est `Postman.exe`.
- **`ignoredParents` :** processus intermédiaires à sauter (même syntaxe que `process`). Par défaut, si la clé est absente : `cmd.exe`, `rundll32.exe`, `explorer.exe`. Si une app passe par un helper (`node.exe`, `python.exe`…), ajouter ce helper ici. `[]` désactive la liste.
- **Priorité :** la première règle qui correspond l'emporte, dans l'ordre du fichier.
- **`process` :** nom d'exe (`Postman.exe` ou `Postman`) ou chemin complet, insensible à la casse. Comparé à l'appelant uniquement, pas aux ancêtres plus lointains.
- **`urlContains` :** sous-chaîne de l'URL complète, insensible à la casse. Une règle `urlContains` seule s'applique quel que soit l'appelant, même inconnu.
- **`process` + `urlContains` dans une même règle :** les deux doivent correspondre (ET logique). Une règle sans aucune des deux conditions est ignorée.
- **Aucune règle ne correspond :** `defaultProfile`. S'il est vide, Chrome s'ouvre sans `--profile-directory`.
- **Lien non `http`/`https`, ou erreur :** Chrome s'ouvre sans profil. Un clic n'est jamais perdu.
- **Format :** les commentaires `//` et les virgules finales sont tolérés.
- **`chromePath` :** s'il est absent ou invalide, recherche dans Program Files puis dans `%LOCALAPPDATA%`.

Le nom du dossier de chaque profil s'obtient avec `router.exe --list-profiles`, ou dans `chrome://version` (ligne « Chemin d'accès au profil »).

## Log

`%APPDATA%\BrowserRouter\router.log` contient une ligne par appel, avec des champs séparés par des tabulations :

```
2026-11-26T10:12:03.418+01:00	chain=cmd.exe(9120) < Postman.exe(8412) < explorer.exe(4410)	caller=Postman.exe(8412)	url=https://example.com/oauth/callback	rule=rule#1 process=Postman.exe	profile=Profile 2	ms=14
```

`chain` liste les parents du plus proche au plus lointain (`A < B` : A lancé par B). `caller` est l'appelant retenu après `ignoredParents`.

L'URL est réduite à schéma + hôte + chemin : pas de query string, de fragment ni d'identifiants, donc pas de code ni de token OAuth dans le log. Pour les schémas non web, seul le schéma est conservé. Au-delà de 1 Mo, le fichier est renommé `router.1.log`.

## Simulation (Windows Sandbox)

Tests de bout en bout dans une sandbox jetable, sans toucher à la config ni au navigateur par défaut de l'hôte :

```powershell
simulation\New-Sandbox.ps1 -Template Basic -Build -Launch
```

- `Basic` : réseau coupé, faux Chrome, cas automatiques, rapport PASS/FAIL dans `simulation\results\`.
- `Chrome` : vrai Chrome installé dans la sandbox, tests manuels.

Détails : [simulation/README.md](simulation/README.md).

## Structure

```
src/BrowserRouter/        router.exe (WinExe, net8.0-windows)
  Program.cs              point d'entrée : commande ou routage
  Commands                --register, --unregister, --list-profiles, --test, --help
  ConsoleOutput           sortie des commandes (pipe, console parente ou boîte de dialogue)
  Registration            clés HKCU, lecture seule de UserChoice
  ChromeProfiles          lecture de Local State
  ParentProcessResolver   chaîne des parents (NtQueryInformationProcess, repli Toolhelp32) + chemin d'image
  RuleEngine              appelant (ignoredParents) + choix du profil
  ChromeLauncher          construction de la ligne de commande Chrome
  Config                  modèle + System.Text.Json source-generated
  Logger                  log une ligne, assainissement des URL, rotation
  NativeMethods           P/Invoke (LibraryImport)
tests/BrowserRouter.Tests xUnit
simulation/               Windows Sandbox : templates .wsb, scripts, scénarios, SimHelper
```

## Choix techniques

- **Démarrage rapide :** pas de WMI ni de framework lourd. P/Invoke source-generated, JSON source-generated, `InvariantGlobalization`.
- **Accès aux processus élevés :** `QueryFullProcessImageName` avec `PROCESS_QUERY_LIMITED_INFORMATION` suffit.
- **PID recyclés :** un parent qui a démarré après l'enfant est ignoré.
- **`--single-argument` :** comme le handler officiel de Chrome. Tout ce qui suit est traité comme une URL, jamais comme un flag ; une « URL » `--disable-web-security` ne peut pas injecter d'option.
- **Jamais de `ShellExecute` sur l'URL :** le routeur étant le navigateur par défaut, il bouclerait sur lui-même.

## Limites connues

- **WAM / WebView2 :** les apps qui s'authentifient via Web Account Manager (Office, Teams, comptes Microsoft intégrés) ou une WebView2 embarquée n'ouvrent pas de navigateur. Rien à router.
- **Apps UWP / packagées :** le lien passe par un broker système. Le parent vu est alors `svchost.exe`, `RuntimeBroker.exe` ou `explorer.exe`, pas l'app, et la remontée de chaîne ne retrouve pas l'app. Une règle `urlContains` reste possible.
- **Parent déjà terminé :** si un intermédiaire (`cmd.exe /c start …`) s'est fermé avant la lecture, la chaîne s'arrête là. Le routeur retombe alors sur `urlContains` ou sur `defaultProfile`.
- **Lancement indirect :** si l'app délègue l'ouverture à un processus déjà lancé (`explorer.exe`, service de mise à jour), le vrai appelant est invisible.
- **Choix du navigateur par défaut :** il reste manuel (`ms-settings:defaultapps`). Le hash `UserChoice` l'empêche par script, et ce n'est volontairement pas contourné.
- **Profils :** `--profile-directory` attend le nom du dossier (`Profile 2`), pas le nom affiché.
