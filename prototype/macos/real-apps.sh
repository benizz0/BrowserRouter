#!/usr/bin/env bash
# Prototype macOS (7a) : les questions que smoke.sh laisse ouvertes, avec de vraies applications.
#   1. Chrome / Firefox déjà ouverts : le binaire lancé avec un profil passe-t-il l'URL à la bonne instance ?
#   2. La sonde signée ad hoc est-elle proposée, puis acceptée, comme navigateur par défaut (sans / avec public.html) ?
#   3. keySenderPIDAttr donne-t-il l'application réelle pour NSWorkspace, Terminal et Aperçu ?
# CI SEULEMENT (machine jetable) : change le navigateur par défaut, répond à la confirmation système et ferme les
# navigateurs. Sur un vrai Mac, suivre la procédure manuelle du README.
# Une réponse « non » est un résultat, pas un échec : seul un banc d'essai cassé fait échouer le script.
# Usage : real-apps.sh [--only browsers|default] [--results <dossier>]     (après build.sh)
#   --only browsers : question 1 ; --only default : questions 2 et 3. Indépendantes : si l'une échoue, l'autre tourne quand même.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
results="$here/results/real-apps"
part=all
while [ $# -gt 0 ]; do
  case "$1" in
    --only) part="$2"; shift 2 ;;
    --results) results="$2"; shift 2 ;;
    *) echo "option inconnue : $1" >&2; exit 2 ;;
  esac
done

case "$part" in all|browsers|default) ;; *) echo "partie inconnue : $part" >&2; exit 2 ;; esac
[ "$(uname -s)" = Darwin ] || { echo "real-apps.sh : macOS uniquement" >&2; exit 1; }
[ "${CI:-}" = true ] || { echo "real-apps.sh : CI uniquement (change le navigateur par défaut). Vrai Mac : voir README.md" >&2; exit 1; }
[ -d "$here/out/BrowserRouterProbe.app" ] || { echo "bundle absent : lancer d'abord prototype/macos/build.sh" >&2; exit 1; }
for tool in python3 sqlite3 osascript; do
  command -v "$tool" >/dev/null || { echo "outil absent : $tool" >&2; exit 1; }
done

bundle_id=local.browserrouter.probe
app="$HOME/Applications/BrowserRouterProbe.app"
log_dir="$HOME/Library/Logs/BrowserRouterProbe"
log="$log_dir/probe.jsonl"
lsregister=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister
chrome="/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
chrome_data="$HOME/Library/Application Support/Google/Chrome"
firefox="/Applications/Firefox.app/Contents/MacOS/firefox"
firefox_data="$HOME/Library/Application Support/Firefox/Profiles"
port=8791
base="http://127.0.0.1:$port"

rm -rf "$results"
mkdir -p "$results/shots" "$results/www" "$HOME/Applications"
results="$(cd "$results" && pwd)"
work="$(mktemp -d)"
server_log="$results/server.log"
: > "$results/checks.txt"
: > "$results/answers.tsv"
: > "$results/sent.tsv"
: > "$results/ui.txt"

# --- Outils -----------------------------------------------------------------------------------------------
failures=0
now_ms() { perl -MTime::HiRes=time -e 'printf "%d\n", time * 1000'; }
sent() { printf '%s\t%s\n' "$1" "$(now_ms)" >> "$results/sent.tsv"; }
# Chaque ligne porte le temps écoulé : un blocage se situe d'un coup d'œil dans le journal du job.
say() { printf '%4d s  %s\n' "$SECONDS" "$*" | tee -a "$results/checks.txt"; }
ok() { say "OK    $*"; }
ko() { say "ÉCHEC $*"; failures=$((failures + 1)); }
info() { say "INFO  $*"; }
# answer <question> <oui|non|indéterminé> <détail>
answer() {
  local detail; detail="$(printf '%s' "$3" | tr '\t\n' '  ')"
  printf '%s\t%s\t%s\n' "$1" "$2" "$detail" >> "$results/answers.tsv"
  say "RÉP.  $1 : $2 ($detail)"
}
# Toute commande qui parle au système (open, screencapture, osascript) peut attendre une fenêtre que personne ne
# fermera : toujours par with_timeout.
# with_timeout <secondes> <commande…> : tue la commande au bout du délai (code 124).
with_timeout() {
  perl -e 'my $t = shift; my $p = fork; if (!$p) { exec @ARGV or exit 127 } $SIG{ALRM} = sub { kill 9, $p; exit 124 };
           alarm $t; waitpid $p, 0; exit($? & 127 ? 128 + ($? & 127) : $? >> 8)' "$@"
}
shots=1
shot() {
  [ "$shots" = 1 ] || return 0
  with_timeout 10 screencapture -x "$results/shots/$1.png" 2>/dev/null || { shots=0; info "screencapture ne répond pas : plus de captures"; }
}
launch() { with_timeout 25 open "$@" || info "open sans réponse ou en échec : $*"; }
url_of() { echo "$base/?case=$1"; }
# until_true <secondes> <commande…>
until_true() {
  local deadline=$(( $(date +%s) + $1 )); shift
  until "$@"; do
    [ "$(date +%s)" -ge "$deadline" ] && return 1
    sleep 0.3
  done
}
in_file() { [ -f "$2" ] && grep -q -- "$1" "$2"; }
probe_got() { in_file "case=$1\"" "$log"; }
page_loaded() { in_file "GET /?case=$1 " "$server_log"; }
running() { pgrep -x "$1" >/dev/null; }
not_running() { ! running "$1"; }
probe_gone() { ! pgrep -f "BrowserRouterProbe.app/Contents/MacOS/BrowserRouterProbe" >/dev/null; }
count_running() { { pgrep -x "$1" || true; } | wc -l | tr -d ' '; }
stop_app() {
  pkill -x "$1" 2>/dev/null || return 0
  until_true 15 not_running "$1" || { pkill -9 -x "$1" 2>/dev/null || true; sleep 1; }
}
stop_probe() { pkill -f "BrowserRouterProbe.app/Contents/MacOS/BrowserRouterProbe" 2>/dev/null || true; until_true 5 probe_gone || true; }
# forward_to <binaire> <argument…> : réglage de la sonde, tableau au format plist (un argument peut commencer par « - »).
forward_to() {
  local list="" a
  defaults write "$bundle_id" ForwardExecutable -string "$1"; shift
  for a in "$@"; do list="$list${list:+,}\"$a\""; done
  defaults write "$bundle_id" ForwardArguments "($list)"
}
# install_probe [bundle]
install_probe() {
  stop_probe
  rm -rf "$app"
  cp -R "${1:-$here/out/BrowserRouterProbe.app}" "$app"
  "$lsregister" -f "$app"
}
frontmost() {
  with_timeout 10 osascript -l JavaScript -e 'ObjC.import("AppKit"); $.NSWorkspace.sharedWorkspace.frontmostApplication.localizedName.js' 2>/dev/null || echo '?'
}
default_handler() {
  with_timeout 10 osascript -l JavaScript -e 'ObjC.import("AppKit"); $.NSWorkspace.sharedWorkspace.URLForApplicationToOpenURL($.NSURL.URLWithString("https://example.com/")).path.js' 2>/dev/null || echo '?'
}

cleanup() {
  stop_probe
  pkill -x "Google Chrome" 2>/dev/null || true
  pkill -x firefox 2>/dev/null || true
  pkill -x Terminal 2>/dev/null || true
  pkill -x Preview 2>/dev/null || true
  [ -n "${server_pid:-}" ] && kill "$server_pid" 2>/dev/null || true
  defaults delete "$bundle_id" >/dev/null 2>&1 || true
  [ -f "$log" ] && cp "$log" "$results/probe.jsonl"
  "$lsregister" -u "$app" >/dev/null 2>&1 || true
  rm -rf "$app" "$log_dir" "$work"
}
trap cleanup EXIT

# Interface : JavaScript for Automation par System Events (accessibilité accordée à osascript sur les runners GitHub).
cat > "$work/ui.js" <<'JS'
ObjC.import('Foundation');
ObjC.import('CoreGraphics');
const se = Application('System Events');

function attempt(f, fallback) { try { const v = f(); return v === null || v === undefined ? fallback : v; } catch (e) { return fallback; } }

function processNamed(name) {
  const found = attempt(() => se.processes.whose({ name: name })(), []);
  return found.length ? found[0] : null;
}

// Éléments d'une fenêtre, à plat : rôle, nom, description, valeur.
function elements(name) {
  const p = processNamed(name);
  if (!p) return [];
  const out = [];
  attempt(() => p.windows(), []).forEach(w => {
    out.push(w);
    attempt(() => w.entireContents(), []).forEach(e => out.push(e));
  });
  return out;
}

function label(e) {
  return ['role', 'name', 'description', 'value'].map(k => String(attempt(() => e[k](), '')).slice(0, 120)).join(' | ');
}

const commands = {
  // dump <processus> : contenu des fenêtres.
  dump(name) { return elements(name).map(label).join('\n'); },

  // press <secondes> <texte> <processus…> : appuie sur le premier bouton dont le nom contient ce texte.
  press(seconds, text, ...names) {
    const deadline = Date.now() + Number(seconds) * 1000;
    while (Date.now() < deadline) {
      for (const name of names) {
        for (const e of elements(name)) {
          if (attempt(() => e.role(), '') !== 'AXButton') continue;
          const title = String(attempt(() => e.name(), '') || attempt(() => e.description(), ''));
          if (title.includes(text)) {
            e.actions.byName('AXPress').perform();
            return name + ' : ' + title;
          }
        }
      }
      delay(0.5);
    }
    throw new Error('bouton introuvable : ' + text);
  },

  // popup <secondes> <processus> <texte> : choix du menu local dont le libellé contient ce texte (valeur en premier).
  popup(seconds, name, text) {
    const deadline = Date.now() + Number(seconds) * 1000;
    while (Date.now() < deadline) {
      for (const e of elements(name)) {
        if (attempt(() => e.role(), '') !== 'AXPopUpButton' || !label(e).includes(text)) continue;
        const value = String(attempt(() => e.value(), '?'));
        e.actions.byName('AXPress').perform();
        delay(1);
        const items = attempt(() => e.menus[0].menuItems.name(), []).filter(n => n);
        se.keyCode(53); // Échap
        return ['valeur: ' + value].concat(items.map(n => 'choix: ' + n)).join('\n');
      }
      delay(1);
    }
    throw new Error('menu local introuvable : ' + text);
  },

  // click <processus> <fraction x> <fraction y> <clics> <cmd|-> : vrai clic de souris dans la première fenêtre.
  click(name, fx, fy, count, modifier) {
    const p = processNamed(name);
    if (!p) throw new Error('processus absent : ' + name);
    p.frontmost = true;
    delay(0.5);
    const w = p.windows[0];
    const position = w.position(), size = w.size();
    const point = $.CGPointMake(position[0] + size[0] * Number(fx), position[1] + size[1] * Number(fy));
    const flags = modifier === 'cmd' ? 0x100000 : 0;
    const post = (type, clicks) => {
      const event = $.CGEventCreateMouseEvent($(), type, point, 0);
      if (clicks) $.CGEventSetIntegerValueField(event, 1, clicks); // kCGMouseEventClickState
      $.CGEventSetFlags(event, flags);
      $.CGEventPost(0, event); // kCGHIDEventTap
      delay(0.05);
    };
    post(5, 0); // déplacement
    for (let n = 1; n <= Number(count); n++) { post(1, n); post(2, n); }
    return Math.round(point.x) + ',' + Math.round(point.y);
  },
};

function run(argv) { return commands[argv[0]](...argv.slice(1)); }
JS
ui() { with_timeout 60 osascript -l JavaScript "$work/ui.js" "$@"; }
dump_ui() { { echo "=== $1 : $2"; with_timeout 20 osascript -l JavaScript "$work/ui.js" dump "$2" 2>&1 || true; echo; } >> "$results/ui.txt"; }
# diagnose <cas> <processus> : capture, fenêtres (y compris une demande du système) et processus.
diagnose() {
  shot "$1"
  dump_ui "$1" "$2"; dump_ui "$1" CoreServicesUIAgent; dump_ui "$1" UserNotificationCenter
  { echo "=== $1"; ps -axo pid,ppid,etime,command | grep -iE "chrome|firefox|coreservicesui|usernotificationcenter|BrowserRouterProbe" | grep -v grep | cut -c1-200 || true; } >> "$results/ps.txt"
}

# Premier maillon de senderChain pour un cas : « exécutable<TAB>bundle id<TAB>PID ».
sender_of() {
  python3 - "$log" "$1" <<'PY'
import json, os, sys
for line in open(sys.argv[1], encoding="utf-8"):
    r = json.loads(line)
    if r.get("kind") == "event" and any(u.endswith("case=" + sys.argv[2]) for u in r["urls"]):
        s = (r["senderChain"] or [{}])[0]
        print("\t".join([os.path.basename(s.get("path") or "?"), s.get("bundleId") or "-", str(r["senderPid"])]))
        break
PY
}

# --- Préparation --------------------------------------------------------------------------------------------
info "macOS $(sw_vers -productVersion) ($(uname -m))"
echo '<!doctype html><title>BrowserRouter 7a</title><h1>BrowserRouter 7a</h1>' > "$results/www/index.html"
# Pas de « python3 -m http.server » : il cherche le nom de la machine au démarrage, ce qui fait attendre une minute et
# affiche une demande d'accès au réseau local.
python3 -u - "$port" "$results/www" > /dev/null 2> "$server_log" <<'PY' &
import functools, http.server, socketserver, sys
handler = functools.partial(http.server.SimpleHTTPRequestHandler, directory=sys.argv[2])
socketserver.ThreadingTCPServer.allow_reuse_address = True
socketserver.ThreadingTCPServer(("127.0.0.1", int(sys.argv[1])), handler).serve_forever()
PY
server_pid=$!
until_true 15 curl -fs --max-time 2 -o /dev/null "$base/?case=ready" || { ko "serveur local injoignable"; exit 1; }
rm -rf "$log_dir"
defaults delete "$bundle_id" >/dev/null 2>&1 || true
install_probe

# relay <cas> : envoie l'URL du cas à la sonde, qui la relaie au navigateur réglé par forward_to.
relay() {
  sent "$1"
  launch -a "$app" "$(url_of "$1")"
  until_true 20 probe_got "$1" || { ko "$1 : la sonde n'a pas reçu l'événement"; return 1; }
}

# --- 1. Navigateurs déjà ouverts ----------------------------------------------------------------------------------
# profiles_with <chrome|firefox> <cas> : profils dont l'historique contient le cas. Copie de la base : le navigateur la
# verrouille tant qu'il tourne. Échoue si une base existe mais ne se lit pas : ce n'est pas la preuve d'une absence.
profiles_with() {
  local root file table names name copy="$work/history" suffix rows found=""
  if [ "$1" = chrome ]; then
    root="$chrome_data"; file=History; table=urls; names="Default:Profile 1"
  else
    root="$firefox_data"; file=places.sqlite; table=moz_places; names="br-a:br-b"
  fi
  local IFS=:
  for name in $names; do
    [ -f "$root/$name/$file" ] || continue
    rm -f "$copy" "$copy-wal" "$copy-journal"
    for suffix in "" -wal -journal; do
      if [ -f "$root/$name/$file$suffix" ]; then cp "$root/$name/$file$suffix" "$copy$suffix" || return 1; fi
    done
    rows="$(sqlite3 "$copy" "select count(*) from $table where url like '%case=$2'" 2>> "$results/sqlite-errors.txt")" || return 1
    if [ "$rows" -gt 0 ]; then found="$found${found:+, }$name"; fi
  done
  echo "$found"
}
in_history() { local found; found="$(profiles_with "$1" "$2")" && [ -n "$found" ]; }
readable() { profiles_with "$1" "$2" > "$work/profiles"; }

# browse <processus> <cas> : relaie l'URL, attend la page, note l'état du navigateur à ce moment-là.
browse() {
  info "$2 : envoi"
  relay "$2" || { diagnose "$2" "$1"; return 0; }
  if until_true 20 page_loaded "$2"; then
    sleep 1
    echo "processus : $(count_running "$1") ; au premier plan : $(frontmost)" > "$work/$2.state"
    shot "$2"
  else
    diagnose "$2" "$1"
  fi
}

# judge <chrome|firefox> <cas> <question> <profil attendu, ou vide : aucun historique> [<cas témoin>]
# Une absence ne compte que si le cas témoin, ouvert ensuite dans le même profil, est bien dans l'historique.
judge() {
  local profiles verdict=non
  if [ ! -f "$work/$2.state" ]; then
    answer "$3" non "page jamais chargée (capture $2.png, ui.txt)"
    return 0
  fi
  if ! until_true 5 readable "$1" "$2"; then # la copie peut tomber pendant une écriture
    answer "$3" indéterminé "historique illisible (sqlite-errors.txt) ; $(cat "$work/$2.state")"
    return 0
  fi
  profiles="$(cat "$work/profiles")"
  if [ -z "$4" ] && [ -z "$profiles" ] && ! in_history "$1" "$5"; then
    answer "$3" indéterminé "cas témoin $5 absent de l'historique ; $(cat "$work/$2.state")"
    return 0
  fi
  [ "$profiles" = "$4" ] && verdict=oui
  answer "$3" "$verdict" "historique : ${profiles:-aucun} ; $(cat "$work/$2.state")"
}

test_chrome() {
  [ -x "$chrome" ] || { info "Chrome absent : cas ignorés"; return 0; }
  info "$(with_timeout 20 "$chrome" --version | sed 's/ *$//')"
  stop_app "Google Chrome"
  # Par le binaire, pas par open : le Chrome du runner n'a jamais servi, et open attend la réponse à « app downloaded
  # from the Internet ». « First Run » : Chrome déjà utilisé une fois, donc sans fenêtre de bienvenue.
  mkdir -p "$chrome_data"
  touch "$chrome_data/First Run"
  "$chrome" --no-default-browser-check --profile-directory=Default "$(url_of chrome-setup)" > "$results/chrome.txt" 2>&1 &
  if ! until_true 40 page_loaded chrome-setup; then
    diagnose chrome-setup "Google Chrome"
    ko "Chrome : premier lancement sans chargement de page"
    stop_app "Google Chrome"
    return 0
  fi
  ok "Chrome ouvert sur le profil Default"
  # La fenêtre privée passe avant chrome-other, dans le même profil : une fois chrome-other écrit dans l'historique,
  # l'absence de chrome-private est une vraie réponse, pas une écriture en retard.
  forward_to "$chrome" "--profile-directory=Profile 1" --incognito --single-argument
  browse "Google Chrome" chrome-private
  forward_to "$chrome" "--profile-directory=Profile 1" --single-argument
  browse "Google Chrome" chrome-other
  forward_to "$chrome" --profile-directory=Default --single-argument
  browse "Google Chrome" chrome-same
  until_true 30 in_history chrome chrome-other || true
  until_true 15 in_history chrome chrome-same || true
  judge chrome chrome-other "Chrome ouvert sur Default : URL dans « Profile 1 »" "Profile 1"
  judge chrome chrome-same "Chrome ouvert sur les deux profils : URL dans « Default »" Default
  judge chrome chrome-private "Chrome ouvert : navigation privée, absente de l'historique" "" chrome-other

  stop_app "Google Chrome"
  forward_to "$chrome" "--profile-directory=Profile 1" --single-argument
  browse "Google Chrome" chrome-cold
  if until_true 10 probe_gone && running "Google Chrome"; then
    answer "Chrome lancé par la sonde survit à la sortie de la sonde" oui "sonde terminée, Chrome tourne"
  else
    answer "Chrome lancé par la sonde survit à la sortie de la sonde" non "Chrome : $(count_running "Google Chrome") processus"
  fi
  until_true 30 in_history chrome chrome-cold || true
  judge chrome chrome-cold "Chrome fermé : démarre dans « Profile 1 »" "Profile 1"
  stop_app "Google Chrome"
}

test_firefox() {
  local name code=0
  [ -x "$firefox" ] || { info "Firefox absent : cas ignorés"; return 0; }
  info "$(with_timeout 20 "$firefox" --version | sed 's/ *$//')"
  stop_app firefox
  for name in br-a br-b; do
    mkdir -p "$firefox_data/$name"
    with_timeout 30 "$firefox" --headless -CreateProfile "$name $firefox_data/$name" >/dev/null 2>&1 || info "Firefox : -CreateProfile $name a échoué"
    # Pas d'écran d'accueil ni de question sur le navigateur par défaut : seule l'URL du cas compte.
    cat > "$firefox_data/$name/user.js" <<'PREFS'
user_pref("browser.aboutwelcome.enabled", false);
user_pref("browser.preonboarding.enabled", false);
user_pref("browser.shell.checkDefaultBrowser", false);
user_pref("datareporting.policy.dataSubmissionEnabled", false);
user_pref("termsofuse.bypassNotification", true);
user_pref("toolkit.startup.max_resumed_crashes", -1);
PREFS
  done
  # Arguments actuels du routeur avec un profil. Firefox exige -osint en premier (EnsureCommandlineSafe), sinon il
  # quitte avec le code 127 ; accepté, il resterait ouvert jusqu'au délai (124).
  with_timeout 15 "$firefox" -P br-a -osint -url "$(url_of firefox-osint)" >/dev/null 2>&1 || code=$?
  if [ "$code" = 127 ]; then
    answer "Firefox accepte « -P <profil> -osint -url <url> »" non "quitte aussitôt, code 127"
  else
    answer "Firefox accepte « -P <profil> -osint -url <url> »" oui "code $code (124 : toujours ouvert après 15 s)"
  fi
  stop_app firefox
  forward_to "$firefox" -P br-a -url
  browse firefox firefox-cold
  if ! running firefox; then
    ko "Firefox ne tourne pas après firefox-cold"
    return 0
  fi
  # Fenêtre privée avant firefox-same, même raison que pour Chrome.
  forward_to "$firefox" -P br-a -private-window
  browse firefox firefox-private
  forward_to "$firefox" -P br-a -url
  browse firefox firefox-same
  forward_to "$firefox" -P br-b -url
  browse firefox firefox-other
  for name in cold same other; do
    [ -f "$work/firefox-$name.state" ] && { until_true 20 in_history firefox "firefox-$name" || true; }
  done
  judge firefox firefox-cold "Firefox fermé : démarre dans « br-a »" br-a
  judge firefox firefox-same "Firefox ouvert sur « br-a » : URL dans « br-a »" br-a
  judge firefox firefox-private "Firefox ouvert sur « br-a » : fenêtre privée, absente de l'historique" "" firefox-same
  judge firefox firefox-other "Firefox ouvert sur « br-a » : URL dans « br-b »" br-b
  stop_app firefox
}

if [ "$part" != default ]; then
  test_chrome
  test_firefox
  defaults delete "$bundle_id" >/dev/null 2>&1 || true
fi

# --- 2. Navigateur par défaut -----------------------------------------------------------------------------------
# listed_in_settings <variante> : menu « Default web browser » de Réglages > Bureau et Dock.
listed_in_settings() {
  local out="$results/settings-$1.txt" question="Réglages propose la sonde comme navigateur par défaut ($1)"
  pkill -x "System Settings" 2>/dev/null || true
  sleep 1
  launch "x-apple.systempreferences:com.apple.Desktop-Settings.extension"
  sleep 3
  if ui popup 40 "System Settings" "web browser" > "$out" 2>&1; then
    if grep -q '^choix: .*BrowserRouter' "$out"; then
      answer "$question" oui "$(grep '^choix:' "$out" | sed 's/^choix: //' | tr '\n' ',' | sed 's/,$//; s/,/, /g')"
    else
      answer "$question" non "$(tr '\n' ' ' < "$out")"
    fi
  else
    dump_ui "settings-$1" "System Settings"
    answer "$question" indéterminé "menu illisible : $(tr '\n' ' ' < "$out")"
  fi
  shot "settings-$1"
  pkill -x "System Settings" 2>/dev/null || true
}

is_default() { [ "$(default_handler)" = "$app" ]; }

cat > "$work/set-default.js" <<'JS'
ObjC.import('Foundation');
ObjC.import('CoreServices');
ObjC.bindFunction('LSSetDefaultHandlerForURLScheme', ['int', ['id', 'id']]);
function run(argv) {
  return ['http', 'https'].map(s => s + '=' + $.LSSetDefaultHandlerForURLScheme($(s), $(argv[0]))).join(' ');
}
JS

# become_default <variante> : LSSetDefaultHandlerForURLScheme (prévu pour --register en 7b), puis confirmation système.
become_default() {
  local question="Sonde acceptée comme navigateur par défaut ($1)" pressed
  with_timeout 40 osascript -l JavaScript "$work/set-default.js" "$bundle_id" > "$results/set-default-$1.txt" 2>&1 &
  local setter=$!
  sleep 2
  shot "confirm-$1"
  dump_ui "confirm-$1" CoreServicesUIAgent
  pressed="$(ui press 20 BrowserRouter CoreServicesUIAgent UserNotificationCenter 2>&1 || true)"
  wait "$setter" || true
  if until_true 10 is_default; then
    answer "$question" oui "LSSetDefaultHandlerForURLScheme : $(cat "$results/set-default-$1.txt") ; confirmation : $pressed"
  else
    answer "$question" non "défaut : $(default_handler) ; $(tr '\n' ' ' < "$results/set-default-$1.txt") ; confirmation : $pressed"
  fi
}

test_default() {
  info "navigateur par défaut au départ : $(default_handler)"
  # Les deux variantes sont cherchées dans les Réglages avant tout changement : une fois choisie, la sonde y figure
  # forcément.
  cp -R "$here/out/BrowserRouterProbe.app" "$work/sans-html.app"
  listed_in_settings sans-html
  "$here/build.sh" --html > "$results/build-html.txt" 2>&1 || ko "build.sh --html"
  install_probe
  listed_in_settings avec-html
  install_probe "$work/sans-html.app"
  become_default sans-html
  if ! is_default; then
    install_probe
    become_default avec-html
  fi
}

# --- 3. Applications réelles --------------------------------------------------------------------------------------
# sender_case <cas> <question> <exécutable attendu> : l'URL doit arriver par le navigateur par défaut (la sonde).
sender_case() {
  local name="$1" question="$2" expected="$3" sender verdict=non
  if ! until_true 20 probe_got "$name"; then
    shot "$name"
    answer "$question" indéterminé "aucun événement reçu (capture $name.png)"
    return 0
  fi
  shot "$name"
  sender="$(sender_of "$name")"
  [ "$(printf '%s' "$sender" | cut -f1)" = "$expected" ] && verdict=oui
  answer "$question" "$verdict" "expéditeur : $(printf '%s' "$sender" | tr '\t' ' ')"
  until_true 10 probe_gone || true
}

test_callers() {
  local name
  if is_default; then
    # NSWorkspace openURL: depuis un processus qui reste en vie, comme une application Cocoa.
    sent nsworkspace
    with_timeout 30 osascript -l JavaScript -e "ObjC.import('AppKit'); \$.NSWorkspace.sharedWorkspace.openURL(\$.NSURL.URLWithString('$(url_of nsworkspace)')); delay(8)" >/dev/null 2>&1 &
    sender_case nsworkspace "Appelant réel : NSWorkspace openURL" osascript

    # Terminal : l'URL sur toutes les lignes, Cmd + double-clic n'importe où à gauche.
    printf '#!/bin/bash\nclear\nfor i in $(seq 60); do echo "%s"; done\nsleep 60\n' "$(url_of terminal)" > "$work/terminal.command"
    chmod +x "$work/terminal.command"
    launch -a Terminal "$work/terminal.command"
    sleep 5
    sent terminal
    info "Terminal : Cmd + double-clic en $(ui click Terminal 0.15 0.5 2 cmd 2>&1 || true)"
    sender_case terminal "Appelant réel : Terminal (Cmd + double-clic)" Terminal
    stop_app Terminal

    # Aperçu : PDF d'une page entièrement couverte par un lien.
    python3 - "$work/lien.pdf" "$(url_of preview)" <<'PY'
import sys
path, url = sys.argv[1:]
stream = b"BT /F1 24 Tf 72 400 Td (BrowserRouter 7a) Tj ET"
objects = [
    b"<< /Type /Catalog /Pages 2 0 R >>",
    b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R"
    b" /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>",
    b"<< /Length %d >>\nstream\n%s\nendstream" % (len(stream), stream),
    b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    b"<< /Type /Annot /Subtype /Link /Rect [0 0 612 792] /Border [0 0 0]"
    b" /A << /S /URI /URI (%s) >> >>" % url.encode(),
]
out, offsets = bytearray(b"%PDF-1.4\n"), []
for number, body in enumerate(objects, 1):
    offsets.append(len(out))
    out += b"%d 0 obj\n%s\nendobj\n" % (number, body)
xref = len(out)
out += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1)
out += b"".join(b"%010d 00000 n \n" % offset for offset in offsets)
out += b"trailer << /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (len(objects) + 1, xref)
open(path, "wb").write(out)
PY
    launch -a Preview "$work/lien.pdf"
    sleep 5
    sent preview
    info "Aperçu : clic en $(ui click Preview 0.5 0.6 1 - 2>&1 || true)"
    info "Aperçu : confirmation $(ui press 10 "Open in" Preview 2>&1 || true)" # « Preview will open this link in another app »
    sender_case preview "Appelant réel : lien d'un PDF dans Aperçu" Preview
    stop_app Preview
  else
    for name in NSWorkspace Terminal Aperçu; do
      answer "Appelant réel : $name" indéterminé "la sonde n'est pas le navigateur par défaut"
    done
  fi
}

if [ "$part" != browsers ]; then
  test_default
  test_callers
fi

# --- Résumé ---------------------------------------------------------------------------------------------------
if in_file '"kind":"error"' "$log"; then ko "la sonde a journalisé une erreur : $(grep '"kind":"error"' "$log" | head -n 1)"; fi
{
  echo "## Prototype macOS (7a) : vrais navigateurs et vraies applications"
  echo
  echo "| Question | Réponse | Détail |"
  echo "|---|---|---|"
  sed 's/|/\\|/g' "$results/answers.tsv" | awk -F '\t' '{ printf "| %s | %s | %s |\n", $1, $2, $3 }'
  echo
  echo '```'
  cat "$results/checks.txt"
  echo '```'
  echo
  with_timeout 20 osascript -l JavaScript "$here/summary.js" "$log" "$results/sent.tsv"
} > "$results/summary.md"
cat "$results/summary.md"
[ -n "${GITHUB_STEP_SUMMARY:-}" ] && cat "$results/summary.md" >> "$GITHUB_STEP_SUMMARY"

if [ "$failures" -gt 0 ]; then
  echo "$failures vérification(s) en échec" >&2
  exit 1
fi
