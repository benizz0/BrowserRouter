# Prototype macOS (étape 7a, issue #15)

Sonde jetable qui répond aux questions du prototype macOS avant d'écrire le routage (7b). **Ce n'est pas le routeur** et ce code n'a pas vocation à entrer dans `main` : il est hors de `BrowserRouter.sln`, ne suit pas les règles de `src/` (il écrit un journal à chaque lien reçu) et sera repris proprement en 7b si le prototype est concluant.

## Contenu

| Fichier | Rôle |
|---|---|
| `MacProbe/` | Exécutable C# `net8.0`, Native AOT, sans NuGet. Boucle Cocoa (`NSApplication run`) pilotée par `objc_msgSend` (`LibraryImport`), classe Objective-C créée à l'exécution (`objc_allocateClassPair`, `class_addMethod` avec un pointeur `[UnmanagedCallersOnly]`), gestionnaire `NSAppleEventManager` pour `kInternetEventClass` / `kAEGetURL`. |
| `Info.plist` | `CFBundleURLTypes` `http` / `https`, `LSUIElement`, identifiant provisoire `local.browserrouter.probe`. |
| `build.sh` | Publie en Native AOT (`osx-arm64` ou `osx-x64`), assemble `out/BrowserRouterProbe.app`, signe ad hoc (`codesign -s -`). `--html` ajoute `CFBundleDocumentTypes` (`public.html`). |
| `smoke.sh` | Installe le bundle dans `~/Applications`, l'enregistre (`lsregister`), lui envoie des Apple Events GURL et résume. Ne change jamais le navigateur par défaut, nettoie tout à la fin (sauf `--keep`). |
| `real-apps.sh` | **CI seulement** (machine jetable) : vrais Chrome et Firefox déjà ouverts, choix de la sonde comme navigateur par défaut, vrais clics dans Terminal et Aperçu. Voir plus bas. |
| `summary.js` | Résumé Markdown du journal (JavaScript for Automation, sans `jq` ni `python`). |
| `.github/workflows/macos-prototype.yml` | Exécute `build.sh`, puis `smoke.sh` et les deux parties de `real-apps.sh` sur `macos-latest` pour toute PR qui touche ce dossier. |

## Ce que note la sonde

Une ligne JSON par lancement, événement et sortie dans `~/Library/Logs/BrowserRouterProbe/probe.jsonl` :

- les URL de l'objet direct (une chaîne ou une liste) ;
- `keySenderPIDAttr`, puis pour ce PID et ses parents : chemin (`proc_pidpath`), nom, heure de démarrage (`proc_pidinfo`), bundle id et nom d'app (`NSRunningApplication`) ;
- les attributs `keyOriginalAddressAttr` (`from`) et `keyAddressAttr` (`addr`) : type et valeur ;
- les heures `exec` (démarrage du processus), `Main`, prêt, événement, relais au navigateur.

Réglages, par `defaults write local.browserrouter.probe <clé> …` :

| Clé | Effet |
|---|---|
| `Resident -bool true` | Reste lancée après un événement (sinon quitte 0,5 s après le dernier). |
| `IdleTimeout -int <s>` | Quitte après ce délai sans événement (15 s, 600 s en résident). |
| `ForwardExecutable -string <binaire>` | Lance ce binaire avec l'URL (jamais `open <url>`). |
| `ForwardArguments -array …` | Arguments placés avant l'URL. |

## Lancer

Sur un Mac avec le SDK .NET 8 et les outils en ligne de commande Xcode :

```bash
prototype/macos/build.sh
prototype/macos/smoke.sh            # résultats dans prototype/macos/results/summary.md
```

La CI (`macos-latest`) fait la même chose, lance ensuite `real-apps.sh` (`--only browsers`, puis `--only default`), et publie chaque `summary.md` dans le résumé du job et l'artefact `macos-prototype`.

## `real-apps.sh` : vrais navigateurs et vraies applications

Refuse de démarrer hors CI : il change le navigateur par défaut, répond lui-même à la confirmation système et ferme les navigateurs. Il répond aux questions que `smoke.sh` laisse ouvertes :

- **Navigateur déjà ouvert.** La sonde relaie une URL locale vers le vrai binaire avec un profil. Preuves : la page est chargée (journal d'un serveur sur `127.0.0.1`) et l'URL figure dans l'historique du bon profil, et d'aucun autre (`History` de Chrome, `places.sqlite` de Firefox). Navigation privée : dans aucun historique, alors qu'une URL ouverte ensuite dans le même profil y est. Historique illisible : « indéterminé ».
- **Navigateur par défaut.** Lit la liste de Réglages > Bureau et Dock, puis appelle `LSSetDefaultHandlerForURLScheme` (prévu pour `--register` en 7b) et accepte la confirmation. La liste est lue avec et sans `CFBundleDocumentTypes` (`build.sh --html`).
- **Appelant.** `NSWorkspace openURL:` depuis un processus qui reste en vie, `Cmd` + double-clic dans Terminal, lien d'un PDF dans Aperçu : `senderChain[0]` est-il l'application ?

Une réponse « non » est un résultat, pas un échec : seul un banc d'essai cassé (navigateur qui ne démarre pas, sonde muette) fait échouer le job. Réponses dans `answers.tsv`, captures d'écran dans `shots/`, contenu des fenêtres dans `ui.txt`.

## Vérifications à faire sur un vrai Mac

La CI ne clique pas dans de vraies applications et ne peut pas accepter la confirmation système du navigateur par défaut. Sur un Mac :

1. `prototype/macos/build.sh && prototype/macos/smoke.sh --keep` (laisse la sonde installée).
2. Garder des clics utilisables : relayer vers Chrome, dans un profil, à travers l'instance déjà ouverte :
   ```bash
   defaults write local.browserrouter.probe ForwardExecutable -string "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
   defaults write local.browserrouter.probe ForwardArguments -array "--profile-directory=Profile 1" "--single-argument"
   ```
   Pour Firefox : `ForwardExecutable` `/Applications/Firefox.app/Contents/MacOS/firefox`, `ForwardArguments` `-P` `<profil>` `-url` (sans `-osint` : Firefox l'exige en premier argument, sinon il quitte avec le code 127).
3. Réglages > Bureau et Dock > Navigateur web par défaut : la sonde est-elle proposée ? Sinon, refaire avec `build.sh --html`.
4. La choisir, puis cliquer un lien dans Slack, Teams, Mail, Messages, Terminal (`Cmd`+clic) et un PDF dans Aperçu. Lire `~/Library/Logs/BrowserRouterProbe/probe.jsonl` (`osascript -l JavaScript prototype/macos/summary.js ~/Library/Logs/BrowserRouterProbe/probe.jsonl /dev/null`) : `senderChain[0]` est-il l'application réelle ?
5. Refaire avec `defaults write local.browserrouter.probe Resident -bool true` pour comparer les délais à froid et à chaud.
6. Remettre le navigateur par défaut, puis supprimer `~/Applications/BrowserRouterProbe.app`, `~/Library/Logs/BrowserRouterProbe` et `defaults delete local.browserrouter.probe`.

`BrowserRouterProbe.app/Contents/MacOS/BrowserRouterProbe --describe <pid>` affiche un PID et ses parents, sans lancer la boucle Cocoa.

## Questions de l'issue #15

| Question | Où elle se tranche |
|---|---|
| `keySenderPIDAttr` donne-t-il l'application réelle (Slack, Teams, Mail, Terminal, Messages, Aperçu) ? | CI : expéditeur de `open -a` et `osascript`. Vrai Mac : étape 4. |
| L'interop Cocoa en C# Native AOT est-elle stable ? | CI : build AOT, réception des événements à froid, en liste, en résident. |
| Délai clic → navigateur, à froid contre résident | CI : colonnes de temps du résumé. Vrai Mac : étapes 4 et 5. |
| Un bundle signé ad hoc est-il accepté comme gestionnaire `http` / `https` et proposé comme navigateur par défaut ? | CI : liste LaunchServices. Vrai Mac : étape 3. |
| Chrome / Firefox déjà ouverts : le binaire lancé avec un profil transmet-il l'URL à l'instance existante ? | Vrai Mac : étape 2. |
