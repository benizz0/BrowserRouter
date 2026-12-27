#!/usr/bin/env bash
# Test de bout en bout macOS (étape 7b), équivalent de simulation/linux/e2e.sh.
#
# CI SEULEMENT (machine jetable) : LaunchServices ignore HOME, tout se passe donc dans le vrai compte. Le script
# installe l'application, remplace config.json, change le navigateur par défaut et répond à la confirmation du système.
#
#   1. build/install.sh --no-default : bundle signé, lien dans le PATH, connu de LaunchServices, défaut inchangé.
#   2. Cas : une application (applet AppleScript nommé Postman.app, Code.app...) envoie l'URL à BrowserRouter.app
#      par NSWorkspace, comme un clic ; browserrouter lance un faux navigateur qui note ses arguments. Vérifie les
#      arguments exacts, la fin du processus, et qu'aucun fichier autre que config.json n'est écrit.
#   3. --register : confirmation du système acceptée, puis un lien ouvert sans nommer BrowserRouter.
#   4. --set-app sur un .app, puis un clic de cette application.
#   5. --add-context-menu : service connu de macOS, choisi dans le menu du Finder sur un .app, puis cible choisie
#      dans la liste : règle écrite ;
#      --remove-context-menu ne laisse que les services de l'utilisateur.
#   6. build/install.sh --uninstall : plus d'application, de lien, d'enregistrement ni d'action rapide ; config.json
#      conservé.
#   7. Réinstallation : macOS a retenu le choix du navigateur ; il est rendu à Safari, puis tout est retiré.
#
# Usage : CI=true simulation/macos/e2e.sh [--binary <browserrouter>] [--all-users] [--results <dossier>]
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
RESULTS=$ROOT/simulation/results/macos
BINARY=""
ALL_USERS=0
while [ $# -gt 0 ]; do
    case "$1" in
        --binary) BINARY=$2; shift ;;
        --all-users) ALL_USERS=1 ;;
        --results) RESULTS=$2; shift ;;
        *) echo "option inconnue : $1" >&2; exit 2 ;;
    esac
    shift
done
[ "$(uname -s)" = Darwin ] || { echo "macOS seulement" >&2; exit 2; }
[ "${CI:-}" = true ] || { echo "CI seulement : change le vrai compte (config.json, navigateur par défaut)" >&2; exit 2; }
mkdir -p "$RESULTS"
RESULTS=$(cd "$RESULTS" && pwd)

BUNDLE_ID=io.github.benizz0.browserrouter
DATA_DIR="$HOME/Library/Application Support/BrowserRouter"
if [ "$ALL_USERS" = 1 ]; then
    APP=/Applications/BrowserRouter.app
    ROUTER=/usr/local/bin/browserrouter
else
    APP=$HOME/Applications/BrowserRouter.app
    ROUTER=$HOME/.local/bin/browserrouter
fi

WORK=$(mktemp -d "${TMPDIR:-/tmp}/browserrouter-e2e.XXXXXX")
WORK=$(cd "$WORK" && pwd -P)
FAKEBIN=$WORK/fakebin
CALLERS=$WORK/callers
LOG=$RESULTS/fakebrowser.tsv
REQUEST=$WORK/request
mkdir -p "$FAKEBIN" "$CALLERS"
: > "$LOG"
REPORT=$RESULTS/report.txt
: > "$REPORT"

PASSED=0
FAILED=0
ERRORS=""
fail() { ERRORS="$ERRORS$1; "; }
result() { # nom, détail
    if [ -z "$ERRORS" ]; then
        echo "PASS  $1  ${2:-}" | tee -a "$REPORT"; PASSED=$((PASSED + 1))
    else
        echo "FAIL  $1  $ERRORS" | tee -a "$REPORT"; FAILED=$((FAILED + 1))
    fi
    ERRORS=""
}

# Une commande qui parle au système peut attendre une fenêtre que personne ne fermera : toujours bornée.
with_timeout() {
    perl -e 'my $t = shift; my $p = fork; if (!$p) { exec @ARGV or exit 127 } $SIG{ALRM} = sub { kill 9, $p; exit 124 };
             alarm $t; waitpid $p, 0; exit($? & 127 ? 128 + ($? & 127) : $? >> 8)' "$@"
}
until_true() { # secondes, commande...
    local deadline=$(($(date +%s) + $1)); shift
    until "$@"; do
        [ "$(date +%s)" -lt "$deadline" ] || return 1
        sleep 0.2
    done
}
install_router() {
    if [ "$ALL_USERS" = 1 ]; then set -- --all-users "$@"; fi
    if [ -n "$BINARY" ]; then set -- --binary "$BINARY" "$@"; fi
    "$ROOT/build/install.sh" "$@"
}
line_count() { wc -l < "$LOG" | tr -d ' '; }
has_lines() { [ "$(line_count)" -ge "$1" ]; }
router_gone() { ! pgrep -x browserrouter >/dev/null; }
default_browser() {
    with_timeout 20 osascript -l JavaScript -e 'ObjC.import("AppKit"); $.NSWorkspace.sharedWorkspace.URLForApplicationToOpenURL($.NSURL.URLWithString("https://example.com/")).path.js' 2>/dev/null || echo '?'
}
is_default() { [ "$(default_browser)" = "$APP" ]; }
https_handlers() {
    with_timeout 20 osascript -l JavaScript -e 'ObjC.import("AppKit"); const l = $.NSWorkspace.sharedWorkspace.URLsForApplicationsToOpenURL($.NSURL.URLWithString("https://example.com/")); const r = []; for (let i = 0; i < l.count; i++) r.push(l.objectAtIndex(i).path.js); r.join("\n")' 2>/dev/null || echo '?'
}

# Vie privée : rien d'autre que config.json dans le dossier de config.
check_privacy() {
    local unexpected
    unexpected=$(find "$DATA_DIR" -type f ! -name config.json 2>/dev/null | tr '\n' ' ')
    [ -z "$unexpected" ] || fail "files written: $unexpected"
}
cleanup() {
    pkill -x "System Settings" 2>/dev/null || true
    rm -rf "$WORK"
}
trap cleanup EXIT

# --- Faux navigateurs et applications appelantes ---
for name in google-chrome microsoft-edge firefox; do
    # Une ligne par lancement, écrite en une fois : nom, puis arguments, séparés par des tabulations.
    cat > "$FAKEBIN/$name" <<SCRIPT
#!/bin/sh
line=$name
tab=\$(printf '\t')
for a in "\$@"; do line="\$line\$tab\$a"; done
printf '%s\n' "\$line" >> "$LOG"
SCRIPT
    chmod +x "$FAKEBIN/$name"
done

# L'applet lit l'URL dans $REQUEST, l'ouvre, et reste en vie le temps que le routeur le reconnaisse.
# "direct" : adressée à BrowserRouter.app ; "default" : au navigateur par défaut.
cat > "$WORK/caller.js" <<SCRIPT
ObjC.import('AppKit');
function run() {
  const lines = \$.NSString.stringWithContentsOfFileEncodingError('$REQUEST', 4, null).js.split('\\n');
  const url = \$.NSURL.URLWithString(lines[1]);
  const workspace = \$.NSWorkspace.sharedWorkspace;
  if (lines[0] === 'default') workspace.openURL(url);
  else workspace.openURLsWithApplicationAtURLOptionsConfigurationError(\$([url]), \$.NSURL.fileURLWithPath('$APP'), 0, \$({}), null);
  delay(3);
}
SCRIPT
make_caller() { # nom, identifiant
    local app=$CALLERS/$1.app
    osacompile -l JavaScript -o "$app" "$WORK/caller.js"
    /usr/libexec/PlistBuddy -c "Delete :CFBundleIdentifier" "$app/Contents/Info.plist" 2>/dev/null || true
    /usr/libexec/PlistBuddy -c "Add :CFBundleIdentifier string $2" "$app/Contents/Info.plist"
    xattr -cr "$app"
    codesign --force --deep --sign - "$app" 2>/dev/null
}
make_caller Postman com.example.postman
make_caller Code com.example.code
make_caller Unknown com.example.unknown

click() { # application, direct|default, url
    printf '%s\n%s\n' "$2" "$3" > "$REQUEST"
    # Sans attendre la fin de l'applet : le cas est terminé dès que le navigateur est lancé et le routeur sorti.
    with_timeout 30 open -n "$CALLERS/$1.app" >> "$RESULTS/callers.txt" 2>&1 || fail "caller $1 failed (code $?)"
}

# expect <nom> <ligne attendue, « | » pour séparer> <commande...> : lance la commande, compare le lancement noté.
expect() {
    local name=$1 want before got
    want=$(printf '%s' "$2" | tr '|' '\t')
    shift 2
    before=$(line_count)
    "$@"
    if until_true 20 has_lines $((before + 1)); then
        got=$(sed -n "$((before + 1))p" "$LOG")
        [ "$got" = "$want" ] || fail "expected [$want], got [$got]"
    else
        fail "fake browser was not started"
    fi
    until_true 10 router_gone || fail "browserrouter still running"
    [ "$(line_count)" -le $((before + 1)) ] || fail "more than one browser started"
    check_privacy
    result "$name" "$(printf '%s' "$want" | tr '\t' ' ')"
}

# --- 1. Installation ---
echo "macOS $(sw_vers -productVersion) ($(uname -m))" | tee -a "$REPORT"
rm -rf "$DATA_DIR"
SERVICES=$HOME/Library/Services
WORKFLOW=$SERVICES/BrowserRouter.workflow
if [ "$ALL_USERS" = 1 ] && [ -n "$BINARY" ]; then
    # Installation par utilisateur avec son action rapide, que --all-users doit remplacer.
    { "$ROOT/build/install.sh" --binary "$BINARY" --no-default && "$HOME/.local/bin/browserrouter" --add-context-menu; } \
        > "$RESULTS/install-user.txt" 2>&1 || fail "per-user install failed (see install-user.txt)"
fi
BEFORE=$(default_browser)
install_router --no-default > "$RESULTS/install.txt" 2>&1 || fail "install.sh failed (see install.txt)"
[ -x "$APP/Contents/MacOS/browserrouter" ] || fail "$APP missing"
[ -f "$APP/Contents/Resources/BrowserRouter.icns" ] || fail "icon missing"
codesign --verify --strict "$APP" 2>> "$RESULTS/install.txt" || fail "invalid signature"
[ "$("$ROUTER" --help 2>/dev/null | grep -c -- --set-app)" -ge 1 ] || fail "$ROUTER --help"
https_handlers > "$RESULTS/handlers.txt"
grep -qxF "$APP" "$RESULTS/handlers.txt" || fail "not listed among https handlers"
[ "$(default_browser)" = "$BEFORE" ] || fail "--no-default changed the default browser"
[ ! -e "$DATA_DIR" ] || fail "install wrote $DATA_DIR"
result install "$APP"
if [ "$ALL_USERS" = 1 ] && [ -n "$BINARY" ]; then
    [ ! -e "$HOME/Applications/BrowserRouter.app" ] || fail "per-user application still present"
    grep -qF "&quot;$APP/Contents/MacOS/browserrouter&quot;" "$WORKFLOW/Contents/document.wflow" || fail "Finder action not moved to $APP"
    "$ROUTER" --remove-context-menu >> "$RESULTS/install-user.txt" 2>&1 || fail "--remove-context-menu failed"
    [ ! -e "$WORKFLOW" ] || fail "$WORKFLOW still present"
    result install-replaces-per-user-menu
fi

# --- 2. Cas ---
mkdir -p "$DATA_DIR"
cat > "$DATA_DIR/config.json" <<JSON
{
  // ignoredParents absent : liste macOS par défaut (open, sh, bash, zsh, login)
  "browsers": {
    "chrome": { "path": "$FAKEBIN/google-chrome" },
    "edge": { "path": "$FAKEBIN/microsoft-edge" },
    "firefox": { "path": "$FAKEBIN/firefox" }
  },
  "default": { "browser": "chrome", "profile": "Default" },
  "rules": [
    { "process": "Postman", "urlContains": "/admin", "profile": "Profile 5" },
    { "process": "Postman", "profile": "Profile 2" },
    { "process": "com.example.code", "profile": "Profile 3", "incognito": true },
    { "urlContains": "login.example", "profile": "Profile 4" },
    { "urlContains": "edge.example", "browser": "edge", "profile": "Profile 7", "incognito": true },
    { "urlContains": "firefox.example", "browser": "firefox", "profile": "work", "incognito": true },
    { "urlContains": "unknown-browser.example", "browser": "netscape", "profile": "Ignored" }
  ]
}
JSON
cp "$DATA_DIR/config.json" "$RESULTS/config.json"

U="https://example.com/oauth/callback?code=S%201&state=x;--incognito"
expect app-name "google-chrome|--profile-directory=Profile 2|--single-argument|$U" click Postman direct "$U"
U="https://example.com/admin/users"
expect app-name-and-url "google-chrome|--profile-directory=Profile 5|--single-argument|$U" click Postman direct "$U"
U="https://example.com/device"
expect bundle-id-incognito "google-chrome|--profile-directory=Profile 3|--incognito|--single-argument|$U" click Code direct "$U"
U="https://example.org/"
expect unknown-caller-default "google-chrome|--profile-directory=Default|--single-argument|$U" click Unknown direct "$U"
U="https://edge.example/app"
expect edge-inprivate "microsoft-edge|--profile-directory=Profile 7|--inprivate|--single-argument|$U" click Unknown direct "$U"
U="https://firefox.example/page?a=1&b=2"
expect firefox-private "firefox|-P|work|-private-window|$U" click Unknown direct "$U"
U="https://unknown-browser.example/"
expect unknown-browser-falls-back "google-chrome|--profile-directory=Default|--single-argument|$U" click Unknown direct "$U"

# Commande open : l'expéditeur a souvent déjà fini, les règles par URL s'appliquent quand même.
U="https://login.example/authorize?client_id=X"
expect open-command-url-rule "google-chrome|--profile-directory=Profile 4|--single-argument|$U" with_timeout 25 open -a "$APP" "$U"

before=$(line_count)
with_timeout 25 open -a "$APP" "https://login.example/1" "https://login.example/2" || fail "open failed"
until_true 20 has_lines $((before + 2)) || true
got=$(tail -n "+$((before + 1))" "$LOG" | awk -F '\t' '{ print $NF }' | sort | tr '\n' ' ')
[ "$got" = "https://login.example/1 https://login.example/2 " ] || fail "got: $got"
until_true 10 router_gone || fail "browserrouter still running"
result two-links "$got"

before=$(line_count)
"$ROUTER" --test "https://login.example/x" > "$RESULTS/test.txt" 2>&1 || true
grep -qE '^Profil +: Profile 4$' "$RESULTS/test.txt" || fail "--test output (see test.txt)"
sleep 1
[ "$(line_count)" = "$before" ] || fail "--test started a browser"
check_privacy
result test-command

# --- 3. Navigateur par défaut ---
# press.js <texte> : confirmation du système, bouton dont le libellé contient ce texte (accessibilité accordée à
# osascript sur les machines GitHub).
cat > "$WORK/press.js" <<'SCRIPT'
const se = Application('System Events');
function attempt(f, fallback) { try { const v = f(); return v === null || v === undefined ? fallback : v; } catch (e) { return fallback; } }
function run(argv) {
  const deadline = Date.now() + 15000;
  while (Date.now() < deadline) {
    for (const name of ['CoreServicesUIAgent', 'UserNotificationCenter']) {
      for (const p of attempt(() => se.processes.whose({ name: name })(), [])) {
        for (const w of attempt(() => p.windows(), [])) {
          for (const e of attempt(() => w.entireContents(), [])) {
            if (attempt(() => e.role(), '') !== 'AXButton') continue;
            const title = String(attempt(() => e.name(), '') || attempt(() => e.description(), ''));
            if (title.includes(argv[0])) { e.actions.byName('AXPress').perform(); return title; }
          }
        }
      }
    }
    delay(0.5);
  }
  throw new Error('confirmation introuvable');
}
SCRIPT
with_timeout 60 "$ROUTER" --register > "$RESULTS/register.txt" 2>&1 &
register=$!
pressed=$(with_timeout 60 osascript -l JavaScript "$WORK/press.js" BrowserRouter 2>&1 || true)
wait "$register" || fail "--register failed (see register.txt)"
until_true 15 is_default || { fail "default browser: $(default_browser) ; confirmation: $pressed"; screencapture -x "$RESULTS/register.png" 2>/dev/null || true; }
case "$pressed" in *"introuvable"*) fail "no system confirmation" ;; esac
result register "$pressed"

U="https://example.com/from-default"
expect default-browser-click "google-chrome|--profile-directory=Profile 2|--single-argument|$U" click Postman default "$U"
"$ROUTER" --register > "$RESULTS/register-again.txt" 2>&1 || fail "second --register failed"
grep -q "déjà le navigateur par défaut" "$RESULTS/register-again.txt" || fail "second --register asked again"
result register-again

# --- 4. --set-app ---
"$ROUTER" --set-app "$CALLERS/Postman.app" edge --profile "Profile 9" > "$RESULTS/set-app.txt" 2>&1 || fail "--set-app failed (see set-app.txt)"
U="https://example.com/after-set-app"
expect set-app-existing-rule "microsoft-edge|--profile-directory=Profile 9|--single-argument|$U" click Postman direct "$U"
"$ROUTER" --set-app "$CALLERS/Unknown.app" edge >> "$RESULTS/set-app.txt" 2>&1 || fail "--set-app failed (see set-app.txt)"
expect set-app-new-rule "microsoft-edge|--single-argument|$U" click Unknown direct "$U"

# --- 5. Action rapide du Finder ---
# Un profil Firefox dont le nom traverse les trois échappements (sh, AppleScript, XML).
FIREFOX_DIR="$HOME/Library/Application Support/Firefox"
FIREFOX_PROFILE="L'équipe \"pro\" & co"
if [ ! -e "$FIREFOX_DIR/profiles.ini" ]; then
    mkdir -p "$FIREFOX_DIR"
    printf '[Profile0]\nName=%s\nIsRelative=1\nPath=e2e\n' "$FIREFOX_PROFILE" > "$FIREFOX_DIR/profiles.ini"
fi
mkdir -p "$SERVICES/E2E Other.workflow"

service_known() { with_timeout 20 /System/Library/CoreServices/pbs -dump_pboard 2>/dev/null | grep -qF "BrowserRouter.workflow"; }
service_unknown() { ! service_known; }

# finder.js <application> <capture> : choisit BrowserRouter dans le vrai Finder, sur l'application sélectionnée. Clic
# droit d'abord, sinon menu Finder > Services. Capture de chaque menu ouvert.
cat > "$WORK/finder.js" <<'SCRIPT'
const se = Application('System Events');
const app = Application.currentApplication();
app.includeStandardAdditions = true;
function attempt(f, fallback) { try { const v = f(); return v === null || v === undefined ? fallback : v; } catch (e) { return fallback; } }
const name = e => attempt(() => e.name(), '');
const role = e => attempt(() => e.role(), '');
function run(argv) {
  const finder = se.processes.byName('Finder');
  finder.frontmost = true;
  delay(1);
  const contents = () => attempt(() => finder.windows[0].entireContents(), []);
  const contextMenu = () => {
    const icon = contents().find(e => ['AXImage', 'AXTextField', 'AXStaticText'].includes(role(e))
      && [name(e), attempt(() => e.value(), '')].includes(argv[0]));
    attempt(() => icon.actions.byName('AXShowMenu').perform());
    delay(1);
    return contents().find(e => role(e) === 'AXMenuItem' && ['Quick Actions', 'Services'].includes(name(e)));
  };
  const servicesMenu = () => {
    const top = finder.menuBars[0].menuBarItems.byName('Finder');
    attempt(() => top.click());
    delay(1);
    return top.menus[0].menuItems.byName('Services');
  };
  const seen = [];
  for (const [label, open] of [['context', contextMenu], ['services', servicesMenu]]) {
    const parent = attempt(open, null);
    if (parent) attempt(() => parent.click());
    delay(1.5);
    const items = parent ? attempt(() => parent.menus[0].menuItems(), []) : [];
    seen.push(label + ' ' + (parent ? name(parent) : '-') + ' [' + items.map(name).join(', ') + ']');
    attempt(() => app.doShellScript("/usr/sbin/screencapture -x '" + argv[1] + '-' + label + ".png'"));
    const item = items.find(i => name(i) === 'BrowserRouter');
    if (item) {
      item.click();
      return seen.join(' ; ');
    }
    se.keyCode(53);
    se.keyCode(53);
    delay(0.5);
  }
  throw new Error('BrowserRouter absent des menus du Finder : ' + seen.join(' ; '));
}
SCRIPT
# pick.js <libellé> : choisit cette ligne dans la liste affichée par le service, puis OK.
cat > "$WORK/pick.js" <<'SCRIPT'
const se = Application('System Events');
function attempt(f, fallback) { try { const v = f(); return v === null || v === undefined ? fallback : v; } catch (e) { return fallback; } }
function run(argv) {
  const deadline = Date.now() + 40000;
  let seen = [];
  while (Date.now() < deadline) {
    seen = [];
    for (const p of attempt(() => se.processes(), [])) {
      for (const w of attempt(() => p.windows(), [])) {
        const title = attempt(() => w.name(), '');
        seen.push(attempt(() => p.name(), '?') + ':' + title);
        if (title !== 'BrowserRouter') continue;
        const elements = attempt(() => w.entireContents(), []);
        const role = e => attempt(() => e.role(), '');
        const row = elements.filter(e => role(e) === 'AXRow').find(r =>
          attempt(() => r.entireContents(), []).some(e => attempt(() => e.value(), '') === argv[0]));
        const ok = elements.find(e => role(e) === 'AXButton' && attempt(() => e.name(), '') === 'OK');
        if (!row || !ok) { seen.push(elements.map(e => role(e) + '=' + attempt(() => e.value(), '')).join(',')); continue; }
        row.selected = true;
        delay(0.3);
        ok.actions.byName('AXPress').perform();
        return p.name() + ' : ' + argv[0];
      }
    }
    delay(0.5);
  }
  throw new Error('liste introuvable ; fenêtres : ' + seen.join(' | '));
}
SCRIPT
# Après un échec : processus et journal d'Automator, puis le même workflow lancé par la commande automator.
diagnose_finder_action() { # application
    local runner
    {
        ps axo pid,etime,command | grep -iE 'automator|workflow' | grep -v grep || true
        with_timeout 60 log show --last 2m --style compact --info --predicate \
            'process CONTAINS[c] "automator" OR process CONTAINS[c] "workflow" OR eventMessage CONTAINS "BrowserRouter.workflow"' || true
    } > "$RESULTS/finder-action-$1.log" 2>&1
    with_timeout 20 automator -v -i "$CALLERS/$1.app" "$WORKFLOW" > "$RESULTS/finder-action-$1-automator.txt" 2>&1 &
    runner=$!
    sleep 12
    screencapture -x "$RESULTS/finder-action-$1-automator.png" 2>/dev/null || true
    wait "$runner" || true
    pkill -f com.apple.automator.runner || true   # sa liste resterait ouverte pour le cas suivant
}
config_changed() { ! cmp -s "$WORK/config-before.json" "$DATA_DIR/config.json"; }
finder_action() { # application, libellé
    local menu picked
    cp "$DATA_DIR/config.json" "$WORK/config-before.json"
    open -R "$CALLERS/$1.app"   # fenêtre du Finder, application sélectionnée
    sleep 2
    if ! menu=$(with_timeout 90 osascript -l JavaScript "$WORK/finder.js" "$1" "$RESULTS/finder-menu-$1" 2>&1); then
        fail "$menu"
        diagnose_finder_action "$1"
        return
    fi
    echo "$menu" >> "$RESULTS/finder-action.txt"
    if ! picked=$(with_timeout 60 osascript -l JavaScript "$WORK/pick.js" "$2" 2>&1); then
        fail "list: $picked"
        screencapture -x "$RESULTS/finder-action-$1.png" 2>/dev/null || true
        diagnose_finder_action "$1"
        return
    fi
    echo "$picked" >> "$RESULTS/finder-action.txt"
    # Le service continue après le choix : la règle est écrite un peu plus tard.
    until_true 15 config_changed || fail "config.json unchanged after the choice"
}

"$ROUTER" --add-context-menu > "$RESULTS/context-menu.txt" 2>&1 || fail "--add-context-menu failed (see context-menu.txt)"
cp -R "$WORKFLOW" "$RESULTS/" || fail "$WORKFLOW missing"
plutil -lint "$WORKFLOW/Contents/Info.plist" "$WORKFLOW/Contents/document.wflow" >> "$RESULTS/context-menu.txt" 2>&1 || fail "invalid plist"
until_true 20 service_known || fail "service unknown to macOS"
with_timeout 20 /System/Library/CoreServices/pbs -dump_pboard > "$RESULTS/services.txt" 2>&1 || true
check_privacy
result context-menu-add "$WORKFLOW"

finder_action Postman "Firefox : $FIREFOX_PROFILE"
U="https://example.com/after-finder-action"
expect finder-action-profile "firefox|-P|$FIREFOX_PROFILE|-url|$U" click Postman direct "$U"
finder_action Unknown "Aucune règle (cible par défaut)"
expect finder-action-no-rule "google-chrome|--profile-directory=Default|--single-argument|$U" click Unknown direct "$U"

"$ROUTER" --remove-context-menu >> "$RESULTS/context-menu.txt" 2>&1 || fail "--remove-context-menu failed"
[ ! -e "$WORKFLOW" ] || fail "$WORKFLOW still present"
[ -d "$SERVICES/E2E Other.workflow" ] || fail "another service was removed"
[ -z "$(find "$SERVICES" -name '.browserrouter*')" ] || fail "temporary folder left in $SERVICES"
until_true 20 service_unknown || fail "service still known to macOS"
result context-menu-remove "other services kept"
rmdir "$SERVICES/E2E Other.workflow"
"$ROUTER" --add-context-menu >> "$RESULTS/context-menu.txt" 2>&1 || fail "--add-context-menu (before uninstall) failed"

# --- 6. Désinstallation ---
cp "$APP/Contents/MacOS/browserrouter" "$WORK/browserrouter"   # pour la réinstallation plus bas, sans republier
install_router --uninstall > "$RESULTS/uninstall.txt" 2>&1 || fail "install.sh --uninstall failed (see uninstall.txt)"
[ ! -e "$APP" ] || fail "$APP still present"
[ ! -e "$ROUTER" ] && [ ! -L "$ROUTER" ] || fail "$ROUTER still present"
[ ! -e "$WORKFLOW" ] || fail "$WORKFLOW still present"
! https_handlers | grep -qF "BrowserRouter.app" || fail "still listed among https handlers"
[ -f "$DATA_DIR/config.json" ] || fail "config.json removed"
check_privacy
result uninstall "default: $(default_browser)"

# --- 7. Choix retenu par macOS ---
# macOS garde le choix par identifiant, même sans l'application : réinstallé, BrowserRouter redevient le navigateur par
# défaut (documenté dans README.md). Le rendre à Safari, application installée : sans elle, Safari est déjà le
# navigateur effectif et la demande ne change rien. L'exécution suivante part ainsi d'un état neuf.
BINARY=$WORK/browserrouter
install_router --no-default > "$RESULTS/reinstall.txt" 2>&1 || fail "reinstall failed (see reinstall.txt)"
until_true 10 is_default || fail "choice not kept after reinstall: $(default_browser)"
cat > "$WORK/safari.js" <<'SCRIPT'
ObjC.import('CoreServices');
ObjC.bindFunction('LSSetDefaultHandlerForURLScheme', ['int', ['id', 'id']]);
$.LSSetDefaultHandlerForURLScheme($('http'), $('com.apple.Safari'));
SCRIPT
with_timeout 40 osascript -l JavaScript "$WORK/safari.js" > "$RESULTS/safari.txt" 2>&1 &
setter=$!
pressed=$(with_timeout 40 osascript -l JavaScript "$WORK/press.js" Safari 2>&1 || true)
wait "$setter" || true
not_default() { ! is_default; }
until_true 10 not_default || { fail "default not given back to Safari: $pressed"; screencapture -x "$RESULTS/safari.png" 2>/dev/null || true; }
install_router --uninstall >> "$RESULTS/uninstall.txt" 2>&1 || fail "second uninstall failed (see uninstall.txt)"
[ ! -e "$APP" ] || fail "$APP still present"
result choice-kept-then-given-back "$pressed"

echo "Résultat : $PASSED réussi(s), $FAILED échec(s). Rapport : $REPORT" | tee -a "$REPORT"
[ "$FAILED" = 0 ]
