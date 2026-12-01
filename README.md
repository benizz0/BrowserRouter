# BrowserRouter

Navigateur par défaut « aiguilleur » pour Windows : chaque lien `http`/`https` s'ouvre dans le **bon profil Chrome selon l'application qui l'a demandé**.

Cas typique : Postman, VS Code ou un autre outil lance son flux OAuth via `ShellExecute`. Le lien part vers le navigateur par défaut, et Chrome l'ouvre dans le dernier profil utilisé, rarement le bon. BrowserRouter est enregistré comme navigateur par défaut : il identifie le processus appelant, choisit le profil d'après tes règles, puis lance Chrome avec le bon `--profile-directory`.

```
Postman.exe ──ShellExecute──▶ browserrouter "https://…" ──▶ chrome.exe --profile-directory="Profile 2" --single-argument "https://…"
```

## Fonctionnalités

- **Règles par application** (`process` : nom d'exe ou chemin complet) et/ou **par URL** (`urlContains`), combinables. La première règle qui correspond l'emporte.
- **Remontée des parents** (4 niveaux) avec une liste de processus intermédiaires à ignorer (`cmd.exe`, `rundll32.exe`…).
- **Navigation privée** par règle (`"incognito": true`), avec ou sans profil.
- **Aucune trace** : rien n'est écrit sur disque à chaque clic, rien n'est envoyé sur le réseau.
- **Rapide** : exe natif de 3 Mo (Native AOT), environ 30 ms par clic.
- **Commandes** pour l'installer et le régler : `--register`, `--list-profiles`, `--config`, `--test` (simulation d'une décision).
- **Un clic n'est jamais perdu** : en cas d'erreur ou de lien non `http(s)`, Chrome s'ouvre quand même, sans profil.

Windows 10/11 x64, Google Chrome. Les autres navigateurs ne sont pas pris en charge (voir [Limites](#limites-connues)).

## Démarrage rapide

Prérequis pour compiler : SDK .NET 8 ou plus récent, PowerShell 7, et les outils C++ de Visual Studio (Build Tools, charge de travail « Développement Desktop en C++ ») pour Native AOT.

```powershell
git clone https://github.com/benizz0/BrowserRouter.git
cd BrowserRouter
build\install.ps1 -AllUsers
```

1. **Installation :** `install.ps1 -AllUsers` publie l'exe, le copie dans `C:\Program Files\BrowserRouter\`, ajoute ce dossier au PATH machine et enregistre BrowserRouter comme navigateur (une invite UAC). Il retire aussi une éventuelle installation par utilisateur.
2. **Navigateur par défaut :** dans la page **Paramètres > Applications par défaut > BrowserRouter** qui s'ouvre, choisis BrowserRouter pour **HTTP** et **HTTPS**. Windows protège ce choix (hash `UserChoice`) : il est forcément manuel, et BrowserRouter ne le contourne pas.
3. **Profils :** dans un nouveau terminal, liste les profils Chrome :
   ```powershell
   browserrouter --list-profiles
   ```
4. **Règles :** ouvre la configuration avec l'éditeur associé aux `.json`. Elle est créée à partir d'un modèle commenté si elle n'existe pas.
   ```powershell
   browserrouter --config
   ```
5. **Vérification :** contrôle une décision sans ouvrir Chrome :
   ```powershell
   browserrouter --test "https://login.microsoftonline.com/" | Out-Host
   ```

**Mise à jour :** relancer `build\install.ps1 -AllUsers`.

**Désinstallation :** choisir un autre navigateur par défaut, puis lancer `build\install.ps1 -AllUsers -Uninstall`. La configuration (`%APPDATA%\BrowserRouter`) est conservée.

**Pourquoi l'admin :** Windows 11 24H2+ n'affiche dans Paramètres > Applications par défaut que les navigateurs enregistrés au niveau machine. Sans droits admin, `build\install.ps1` (sans `-AllUsers`) fait une installation par utilisateur (`%LOCALAPPDATA%\Programs\BrowserRouter`, PATH utilisateur, clés HKCU). Elle fonctionne, mais BrowserRouter ne pourra pas être choisi dans Paramètres sur ces versions de Windows.

## Configuration

`%APPDATA%\BrowserRouter\config.json`. Les commentaires `//` et les virgules finales sont acceptés :

```jsonc
{
  // Chemin de chrome.exe (détecté au premier lancement).
  "chromePath": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",

  // Profil utilisé quand aucune règle ne correspond. "" = Chrome sans --profile-directory.
  "defaultProfile": "Default",

  // Processus intermédiaires sautés en remontant les parents.
  "ignoredParents": ["cmd.exe", "rundll32.exe", "explorer.exe"],

  // "profile" = NOM DU DOSSIER du profil Chrome, pas le nom affiché :
  //   - browserrouter --list-profiles      (dossier, nom affiché, email de tous les profils)
  //   - ou chrome://version dans le profil voulu : dernier dossier de "Chemin d'accès au profil"
  //     (ex. ...\Google\Chrome\User Data\Profile 2  ->  "Profile 2")
  "rules": [
    { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 5" },
    { "process": "Postman.exe", "profile": "Profile 2" },
    { "process": "Code.exe", "profile": "Profile 3" },
    { "urlContains": "login.microsoftonline.com", "profile": "Profile 4" },
    { "urlContains": "banque.example.com", "incognito": true },
    { "process": "C:\\Tools\\MyApp\\MyApp.exe", "profile": "Profile 6" }
  ]
}
```

- **Appelant :** le routeur remonte jusqu'à 4 parents, du plus proche au plus lointain. L'appelant est le premier qui ne figure pas dans `ignoredParents`. Exemple : dans `Postman.exe → cmd.exe → browserrouter.exe`, l'appelant est `Postman.exe`.
- **`ignoredParents` :** processus intermédiaires à sauter, avec la même syntaxe que `process`. Si la clé est absente, la liste par défaut est `cmd.exe`, `rundll32.exe`, `explorer.exe`. Si une app passe par un helper (`node.exe`, `python.exe`…), ajouter ce helper ici. `[]` désactive la liste.
- **Priorité :** la première règle qui correspond l'emporte, dans l'ordre du fichier.
- **`process` :** nom d'exe (`Postman.exe` ou `Postman`) ou chemin complet, insensible à la casse. Comparé à l'appelant uniquement.
- **`urlContains` :** sous-chaîne de l'URL complète, insensible à la casse. Une règle `urlContains` seule s'applique quel que soit l'appelant.
- **`process` + `urlContains` dans une même règle :** les deux doivent correspondre. Une règle sans aucune des deux conditions est ignorée.
- **`"incognito": true` :** navigation privée (`--incognito`). Sans `profile`, la fenêtre privée de Chrome sans profil imposé ; avec `profile`, la fenêtre privée de ce profil. Si une stratégie d'entreprise désactive la navigation privée (`IncognitoModeAvailability`), Chrome ouvre une fenêtre normale.
- **Aucune règle ne correspond :** `defaultProfile`. S'il est vide, Chrome s'ouvre sans `--profile-directory`.
- **`chromePath` :** s'il est absent ou invalide, Chrome est cherché dans Program Files puis dans `%LOCALAPPDATA%`.
- **Éditeur :** les éditeurs en mode JSON strict signalent les commentaires comme des erreurs. Le fichier reste valide pour BrowserRouter. Dans VS Code : `"files.associations": { "**/BrowserRouter/config.json": "jsonc" }`.

## Commandes

| Commande | Effet |
|---|---|
| `browserrouter "<url>"` | routage normal (c'est ce que Windows appelle à chaque clic) |
| `--register [--machine]` | enregistre BrowserRouter comme navigateur pour `http`/`https` : ProgID `BrowserRouterURL`, `Software\Clients\StartMenuInternet\BrowserRouter`, `RegisteredApplications`. Dans HKCU par défaut, dans HKLM avec `--machine` (administrateur). Ouvre ensuite les paramètres si BrowserRouter n'est pas encore le navigateur par défaut |
| `--unregister [--machine]` | supprime uniquement ces clés, dans la même ruche |
| `--list-profiles [<chemin>]` | profils Chrome (dossier, nom affiché, email) lus dans `Local State`. `<chemin>` : un dossier `User Data` ou un fichier `Local State` |
| `--config` | ouvre `config.json` avec l'application associée aux `.json` (« Ouvrir avec » sinon). Crée le modèle commenté s'il manque et indique si le JSON est valide |
| `--test "<url>"` | affiche les parents (ignorés, appelant), la règle, le profil, la navigation privée et la commande Chrome, sans lancer Chrome |
| `--help` | aide |

`browserrouter.exe` n'a pas de fenêtre console (`WinExe`). Depuis PowerShell, ajouter `| Out-Host` pour attendre la fin et récupérer la sortie. Une sortie redirigée est écrite en UTF-8. Lancée par double-clic, une commande affiche son résultat dans une boîte de dialogue.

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
```

- **Tests :** unitaires xUnit, plus des tests d'intégration Win32 (chaîne des parents, registre dans une clé de test isolée).
- **Simulation :** Windows Sandbox jetable, sans toucher à la machine hôte. Le scénario `Basic` (hors ligne, faux Chrome) vérifie le routage de bout en bout, l'injection de flags et l'absence de fichier écrit. Le scénario `Chrome` installe un vrai Chrome pour des tests manuels. Détails : [simulation/README.md](simulation/README.md).
- **Guide pour agents de code :** [AGENTS.md](AGENTS.md) (contraintes et invariants de sécurité).

### Variantes de publication

| Variante | Contenu | Taille | Démarrage (médiane) |
|---|---|---|---|
| `single` | self-contained single-file, JIT | 64 Mo | 81 ms |
| `single-r2r` | + ReadyToRun | 73 Mo | 77 ms |
| `single-r2r-trim` | + trimming | 16,5 Mo | 63 ms |
| **`aot`** (défaut) | Native AOT | **3 Mo** | **32 ms** |

Les temps sont ceux de `browserrouter --test <url>`, soit le travail d'un clic sans lancer Chrome, mesurés de la création du processus à sa fin (i5-1335U, Windows 11). Méthode et résultats : [docs/benchmark.md](docs/benchmark.md). Sans les outils C++ : `build\publish.ps1 -Variant single-r2r-trim`.

- **ReadyToRun seul** n'apporte presque rien : le framework .NET est déjà précompilé.
- **Le trimming** gagne environ 15 ms.
- **Native AOT** divise le temps par 2,5. Le code s'y prête, car il n'utilise pas de réflexion : JSON source-generated et P/Invoke via `LibraryImport`. `IsAotCompatible` garde le build à 0 avertissement trim/AOT.

### Structure

```
src/BrowserRouter/        browserrouter.exe (WinExe, net8.0-windows)
  Program.cs              point d'entrée : commande ou routage
  Commands                --register, --unregister, --list-profiles, --config, --test, --help
  ConsoleOutput           sortie des commandes (pipe, console parente ou boîte de dialogue)
  Registration            clés HKCU / HKLM, lecture seule du choix par défaut
  ChromeProfiles          lecture de Local State
  ParentProcessResolver   chaîne des parents (NtQueryInformationProcess, repli Toolhelp32)
  RuleEngine              appelant (ignoredParents) + choix du profil
  ChromeLauncher          ligne de commande Chrome
  Config                  modèle + System.Text.Json source-generated
  NativeMethods           P/Invoke (LibraryImport)
tests/BrowserRouter.Tests xUnit
build/                    publish.ps1, benchmark.ps1, install.ps1, make-icon.ps1
docs/benchmark.md         dernières mesures
simulation/               Windows Sandbox : templates .wsb, scripts, scénarios, SimHelper
```

## Choix techniques

- **Processus élevés :** `QueryFullProcessImageName` avec `PROCESS_QUERY_LIMITED_INFORMATION` suffit pour lire leur chemin.
- **PID recyclés :** un « parent » qui a démarré après l'enfant est ignoré.
- **`--single-argument` :** comme le handler officiel de Chrome, tout ce qui suit est traité comme une URL et jamais comme un flag. Une « URL » `--disable-web-security` ne peut donc pas injecter d'option.
- **Jamais de `ShellExecute` sur l'URL :** BrowserRouter étant le navigateur par défaut, il se relancerait lui-même en boucle.
- **Windows 11 25H2 :** le choix du navigateur par défaut est stocké dans `UserChoiceLatest`. BrowserRouter le lit, en lecture seule, pour ses messages.

## Limites connues

- **Chrome uniquement :** Chromium, Brave et Vivaldi acceptent les mêmes options via `chromePath`. Edge ignore `--incognito` (il attend `--inprivate`). Firefox n'est pas pris en charge.
- **WAM / WebView2 :** les apps qui s'authentifient via Web Account Manager (Office, Teams, comptes Microsoft intégrés) ou une WebView2 embarquée n'ouvrent pas de navigateur : il n'y a rien à router.
- **Apps UWP / packagées :** le lien passe par un broker système. Le parent vu est alors `svchost.exe`, `RuntimeBroker.exe` ou `explorer.exe`, pas l'app. Une règle `urlContains` reste possible.
- **Parent déjà terminé :** si un intermédiaire (`cmd.exe /c start …`) s'est fermé avant la lecture, la chaîne s'arrête là. Le routeur retombe alors sur `urlContains` ou sur `defaultProfile`.
- **Lancement indirect :** si l'app délègue l'ouverture à un processus déjà lancé (`explorer.exe`, service de mise à jour), le vrai appelant est invisible.
- **Windows 11 24H2+ :** un navigateur enregistré seulement dans HKCU n'apparaît pas dans Paramètres > Applications par défaut, même si le shell le reconnaît. D'où `install.ps1 -AllUsers`. Même constat ailleurs : [LibrePhotos #3070](https://github.com/LibrePhotos/librephotos/pull/3070).

## Licence

[MIT](LICENSE) © 2026 benizz0
