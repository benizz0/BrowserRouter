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

La sandbox démarre, `setup.ps1` s'exécute au logon, puis `report.txt` s'affiche dans une fenêtre PowerShell (Notepad n'existe pas dans la sandbox Windows 11). Compter environ 40 s.
Les résultats restent sur l'hôte dans `results\<horodatage>-<scénario>\` : `report.txt`, `fakechrome.jsonl`, `config.json`, `setup.log`.

Une seule sandbox à la fois. Tout est effacé à la fermeture, sauf `results\`. Après une fermeture forcée, attendre une vingtaine de secondes avant d'en relancer une ; sinon elle peut rester bloquée au démarrage.

## Templates

| Template | Réseau | Chrome | Usage |
|---|---|---|---|
| `Basic` | coupé | faux (`SimHelper` renommé `chrome.exe`) | cas automatiques de `scenarios\basic.json`, PASS/FAIL |
| `Chrome` | activé | vrai (MSI de `installers\`, sinon téléchargé) | tests manuels, fenêtre PowerShell avec commandes d'exemple |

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
- **faux Chrome** (`chrome.exe`) : écrit ses arguments en JSON dans `%FAKECHROME_LOG%`.

## Ajouter un cas

Dans `scenarios\basic.json`, section `cases` :

```json
{
  "name": "mon-cas",
  "caller": "Postman.exe",            // doit figurer dans "callers"
  "mode": "exec",                     // exec | cmd | shell | dryrun (browserrouter --test, sans caller)
  "url": "https://example.com/?code=X",
  "expectProfile": "Profile 2",       // null = Chrome sans --profile-directory
  "expectIncognito": false,           // optionnel : true = --incognito attendu
  "skip": "raison"                    // optionnel : cas pas encore supporté
}
```

Vérifié pour chaque cas : profil reçu par le faux Chrome, URL intacte derrière `--single-argument`, et **aucun fichier autre que `config.json`** dans `%APPDATA%\BrowserRouter` (vie privée : pas de log, pas d'historique).
En mode `dryrun`, on vérifie à la place que la sortie de `--test` (lue par un pipe) affiche le profil attendu, que Chrome n'est pas lancé, et la même absence de fichier.

## Limites

- Le hash `UserChoice` empêche de définir le navigateur par défaut par script : le mode `shell` demande un choix manuel dans `ms-settings:defaultapps` à chaque nouvelle sandbox.
- Les scripts exécutés dans la sandbox (`scripts\*.ps1`) tournent sous Windows PowerShell 5.1 : les garder en ASCII.
