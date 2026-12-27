#!/usr/bin/env bash
# Prototype macOS (7a) : installe la sonde dans ~/Applications, l'enregistre auprès de LaunchServices, lui envoie
# des Apple Events GURL (open -a, osascript) et résume ce qu'elle a reçu : URL, expéditeur (keySenderPIDAttr), temps.
# Ne change jamais le navigateur par défaut. Nettoie tout à la fin (sauf --keep).
# Usage : smoke.sh [--results <dossier>] [--keep]     (après build.sh)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
results="$here/results"
keep=0
while [ $# -gt 0 ]; do
  case "$1" in
    --results) results="$2"; shift 2 ;;
    --keep) keep=1; shift ;;
    *) echo "option inconnue : $1" >&2; exit 2 ;;
  esac
done

bundle_id=local.browserrouter.probe
src="$here/out/BrowserRouterProbe.app"
app="$HOME/Applications/BrowserRouterProbe.app"
log_dir="$HOME/Library/Logs/BrowserRouterProbe"
log="$log_dir/probe.jsonl"
lsregister=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

[ "$(uname -s)" = Darwin ] || { echo "smoke.sh : macOS uniquement" >&2; exit 1; }
[ -d "$src" ] || { echo "bundle absent : lancer d'abord prototype/macos/build.sh" >&2; exit 1; }

mkdir -p "$results" "$HOME/Applications"
results="$(cd "$results" && pwd)"
rm -f "$results/sent.tsv" "$results/checks.txt" "$results/summary.md" "$results/probe.jsonl" \
      "$results/handlers.txt" "$results/fake-browser.txt" "$results/fake-browser.sh"
fake="$results/fake-browser.sh"
fake_out="$results/fake-browser.txt"

failures=0
now_ms() { perl -MTime::HiRes=time -e 'printf "%d\n", time * 1000'; }
# Heure d'envoi de chaque cas (clé = valeur de case= dans l'URL), pour les délais du résumé.
sent() { local t; t="$(now_ms)"; for c in "$@"; do printf '%s\t%s\n' "$c" "$t" >> "$results/sent.tsv"; done; }
ok() { echo "OK    $*" | tee -a "$results/checks.txt"; }
ko() { echo "ÉCHEC $*" | tee -a "$results/checks.txt"; failures=$((failures + 1)); }
info() { echo "INFO  $*" | tee -a "$results/checks.txt"; }
count() { if [ -f "$log" ]; then grep -c -- "$1" "$log" || true; else echo 0; fi; }
# wait_for <motif> <nombre> <secondes>
wait_for() {
  local deadline=$(( $(date +%s) + $3 ))
  while [ "$(count "$1")" -lt "$2" ]; do
    [ "$(date +%s)" -ge "$deadline" ] && return 1
    sleep 0.1
  done
}
probe_pids() { pgrep -f "BrowserRouterProbe.app/Contents/MacOS/BrowserRouterProbe" || true; }
wait_exit() {
  local deadline=$(( $(date +%s) + $1 ))
  while [ -n "$(probe_pids)" ]; do
    [ "$(date +%s)" -ge "$deadline" ] && return 1
    sleep 0.1
  done
}
with_timeout() { perl -e 'alarm shift; exec @ARGV' "$@"; }
stop_probe() { pkill -f "BrowserRouterProbe.app/Contents/MacOS/BrowserRouterProbe" 2>/dev/null || true; wait_exit 5 || true; }
reset_defaults() { defaults delete "$bundle_id" >/dev/null 2>&1 || true; }

cleanup() {
  stop_probe
  reset_defaults
  [ -f "$log" ] && cp "$log" "$results/probe.jsonl"
  if [ "$keep" = 0 ]; then
    "$lsregister" -u "$app" >/dev/null 2>&1 || true
    rm -rf "$app" "$log_dir"
  fi
}
trap cleanup EXIT

# --- Installation -----------------------------------------------------------------------------------------
stop_probe
reset_defaults
rm -rf "$app" "$log_dir"
cp -R "$src" "$app"
"$lsregister" -f "$app"
info "macOS $(sw_vers -productVersion) ($(uname -m)), bundle $app"

# --- 1. LaunchServices propose-t-il la sonde pour https ? ---------------------------------------------------
osascript -l JavaScript - > "$results/handlers.txt" <<'JS'
ObjC.import('AppKit');
const ws = $.NSWorkspace.sharedWorkspace;
const url = $.NSURL.URLWithString('https://example.com/');
const list = ws.URLsForApplicationsToOpenURL(url);
const lines = ['default: ' + ws.URLForApplicationToOpenURL(url).path.js];
for (let i = 0; i < list.count; i++) lines.push('handler: ' + list.objectAtIndex(i).path.js);
lines.join('\n');
JS
if grep -q "handler: .*BrowserRouterProbe.app" "$results/handlers.txt"; then
  ok "LaunchServices liste la sonde (signée ad hoc) parmi les gestionnaires https"
else
  ko "la sonde n'est pas listée parmi les gestionnaires https"
fi
info "$(grep '^default:' "$results/handlers.txt")"

# --- 1b. Mode console --describe (sans boucle Cocoa) : ce shell et ses parents --------------------------------
if describe="$("$app/Contents/MacOS/BrowserRouterProbe" --describe $$ 2>&1)" && printf '%s' "$describe" | grep -q "\"pid\":$$,"; then
  ok "--describe affiche un PID et ses parents"
else
  ko "--describe : $describe"
fi

# --- 2. Démarrage à froid par open -a -----------------------------------------------------------------------
sent open-a-cold
open -a "$app" "https://example.com/?case=open-a-cold"
if wait_for 'case=open-a-cold' 1 20; then ok "open -a : URL reçue par l'Apple Event GURL (démarrage à froid)"; else ko "open -a : aucun événement en 20 s"; fi
if wait_exit 10; then ok "la sonde quitte après l'événement (mode non résident)"; else ko "la sonde ne quitte pas après l'événement"; stop_probe; fi

# --- 3. Deux URL dans une même commande -------------------------------------------------------------------
sent multi-1 multi-2
open -a "$app" "https://example.com/?case=multi-1" "https://example.com/?case=multi-2"
# Chaque URL est cherchée séparément : le journal a une ligne par événement, et un événement peut porter plusieurs URL.
missing=""
for c in multi-1 multi-2; do wait_for "case=$c" 1 20 || missing="$missing $c"; done
if [ -z "$missing" ]; then ok "open -a avec deux URL : les deux reçues"; else ko "open -a avec deux URL, non reçue(s) :$missing"; fi
wait_exit 10 || stop_probe

# --- 4. AppleScript « open location » (expéditeur = osascript ; peut demander l'autorisation Automatisation) ---
sent osascript
if with_timeout 20 osascript -e "tell application id \"$bundle_id\" to open location \"https://example.com/?case=osascript\"" \
     > "$results/osascript.txt" 2>&1 && wait_for 'case=osascript' 1 10; then
  ok "osascript open location : URL reçue"
else
  info "osascript open location : pas d'événement ($(tr '\n' ' ' < "$results/osascript.txt"))"
fi
wait_exit 10 || stop_probe

# --- 5. Relais vers un navigateur (faux) : arguments fixes puis l'URL, par ArgumentList ---------------------
cat > "$fake" <<EOF
#!/bin/sh
{ perl -MTime::HiRes=time -e 'printf "%d", time * 1000'; for a in "\$@"; do printf '\t%s' "\$a"; done; echo; } >> "$fake_out"
EOF
chmod +x "$fake"
defaults write "$bundle_id" ForwardExecutable -string "$fake"
defaults write "$bundle_id" ForwardArguments -array "--profile-directory=Profile 1" "--single-argument"
forward_url='https://example.com/?case=forward&q=a%20b;--incognito'
sent forward
open -a "$app" "$forward_url"
deadline=$(( $(date +%s) + 20 ))
while [ ! -s "$fake_out" ] && [ "$(date +%s)" -lt "$deadline" ]; do sleep 0.1; done
expected="$(printf '\t%s' "--profile-directory=Profile 1" "--single-argument" "$forward_url")"
if [ -s "$fake_out" ] && [ "$(cut -f2- "$fake_out" | head -n 1)" = "${expected#$'\t'}" ]; then
  ok "relais : le navigateur reçoit les arguments fixes puis l'URL intacte, en dernier"
else
  ko "relais : arguments reçus inattendus : $(cat "$fake_out" 2>/dev/null)"
fi
wait_exit 10 || stop_probe
reset_defaults

# --- 6. Mode résident : un démarrage à froid, puis des événements à chaud ------------------------------------
defaults write "$bundle_id" Resident -bool true
defaults write "$bundle_id" IdleTimeout -int 60
sent resident-cold
open -a "$app" "https://example.com/?case=resident-cold"
wait_for 'case=resident-cold' 1 20 || ko "résident : pas d'événement à froid"
cold_pid="$(probe_pids | head -n 1)"
for i in 1 2 3; do
  sleep 1
  sent "resident-warm-$i"
  open -a "$app" "https://example.com/?case=resident-warm-$i"
  wait_for "case=resident-warm-$i" 1 20 || ko "résident : pas d'événement à chaud n° $i"
done
warm_pids="$( (grep 'case=resident-' "$log" || true) | sed -n 's/^{"kind":"event","pid":\([0-9]*\),.*/\1/p' | sort -u | wc -l | tr -d ' ')"
if [ -n "$cold_pid" ] && [ "$warm_pids" = 1 ]; then
  ok "résident : les quatre événements arrivent au même processus (PID $cold_pid)"
else
  ko "résident : $warm_pids processus différents pour quatre événements"
fi
stop_probe
reset_defaults

# --- Résumé ---------------------------------------------------------------------------------------------
if grep -q '"kind":"error"' "$log"; then ko "la sonde a journalisé une erreur : $(grep '"kind":"error"' "$log" | head -n 1)"; fi
{
  echo "## Prototype macOS (7a) : sonde Apple Event"
  echo
  echo '```'
  cat "$results/checks.txt"
  echo '```'
  echo
  echo "### Gestionnaires https vus par LaunchServices"
  echo
  echo '```'
  cat "$results/handlers.txt"
  echo '```'
  echo
  osascript -l JavaScript "$here/summary.js" "$log" "$results/sent.tsv"
} > "$results/summary.md"
cat "$results/summary.md"
[ -n "${GITHUB_STEP_SUMMARY:-}" ] && cat "$results/summary.md" >> "$GITHUB_STEP_SUMMARY"

if [ "$failures" -gt 0 ]; then
  echo "$failures vérification(s) en échec" >&2
  exit 1
fi
