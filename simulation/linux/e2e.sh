#!/usr/bin/env bash
# Test de bout en bout Linux (étape 6c), équivalent du scénario Basic de la Windows Sandbox.
#
# Dans un HOME jetable (XDG_* et PATH isolés, rien n'est écrit dans le vrai compte) :
#   1. build/install.sh --binary ... --yes : copie dans ~/.local/bin, --register, navigateur par défaut ;
#      vérifie le .desktop et "xdg-settings get default-web-browser" = browserrouter.desktop.
#   2. config.json du scénario, puis chaque cas : appelant (SimHelper renommé : Postman, code…)
#      -> xdg-open <url> (générique, ou gio quand XDG_CURRENT_DESKTOP=GNOME) / sh -c / lancement direct
#      -> browserrouter -> faux google-chrome / microsoft-edge / firefox (SimHelper qui note ses arguments).
#      Vérifie navigateur, profil, navigation privée, URL en dernier et inchangée, et qu'aucun fichier autre que
#      config.json n'apparaît dans ~/.config/BrowserRouter.
#   3. Menu contextuel (étape 6d) : faux dolphin / nautilus dans PATH, --add-context-menu ; service menu Dolphin
#      et scripts Nautilus écrits, exécutables ; un script Nautilus lancé sur un lanceur .desktop (comme un clic)
#      écrit la règle, un clic de cette application l'applique ; l'action « Aucune règle » de Dolphin la retire ;
#      --remove-context-menu ne laisse que les fichiers de l'utilisateur.
#   4. build/install.sh --uninstall --yes : plus de binaire, de .desktop ni de browserrouter.desktop dans
#      mimeapps.list, plus de menu contextuel ; un autre navigateur redevient celui par défaut ; config.json conservé.
#
# Prérequis : SDK .NET 8, clang et zlib1g-dev (Native AOT), xdg-utils, jq ; gio (libglib2.0-bin) pour les cas
# "gio" (sinon ignorés), desktop-file-utils facultatif. Pas de serveur X : xdg-open veut seulement $DISPLAY.
#
# Usage : simulation/linux/e2e.sh [--skip-build] [--all-users] [--scenario <json>] [--results <dossier>] [--keep]
#   --all-users : install.sh --all-users (sudo, écrit dans /usr/local) : conteneur ou VM jetable seulement.
# Conteneur (depuis la racine du dépôt) :
#   docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 bash -c \
#     'apt-get update && apt-get install -y clang zlib1g-dev xdg-utils libglib2.0-bin desktop-file-utils jq \
#      && simulation/linux/e2e.sh --all-users'
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
SCENARIO=$ROOT/simulation/scenarios/linux.json
OUT=$ROOT/simulation/out/linux
RESULTS=""
BUILD=1
ALL_USERS=0
KEEP=0
while [ $# -gt 0 ]; do
    case "$1" in
        --skip-build) BUILD=0 ;;
        --all-users) ALL_USERS=1 ;;
        --scenario) SCENARIO=$(cd "$(dirname "$2")" && pwd)/$(basename "$2"); shift ;;
        --results) RESULTS=$2; shift ;;
        --keep) KEEP=1 ;;
        *) echo "option inconnue : $1" >&2; exit 2 ;;
    esac
    shift
done
RESULTS=${RESULTS:-$ROOT/simulation/results/linux-$(date +%Y%m%d-%H%M%S)}
mkdir -p "$RESULTS"
RESULTS=$(cd "$RESULTS" && pwd)

for tool in jq xdg-open xdg-mime xdg-settings; do
    command -v "$tool" >/dev/null || { echo "Prérequis manquant : $tool (paquets xdg-utils, jq)" >&2; exit 2; }
done

case "$(uname -m)" in
    x86_64|amd64) RID=linux-x64 ;;
    aarch64|arm64) RID=linux-arm64 ;;
    *) echo "architecture non prise en charge : $(uname -m)" >&2; exit 2 ;;
esac

if [ "$BUILD" = 1 ]; then
    echo "== Publication ($RID) -> $OUT"
    dotnet publish "$ROOT/src/BrowserRouter/BrowserRouter.csproj" -c Release -r "$RID" -p:PublishAot=true -o "$OUT/router"
    dotnet publish "$ROOT/simulation/tools/SimHelper/SimHelper.csproj" -c Release -r "$RID" --self-contained true \
        -p:PublishSingleFile=true -p:PublishTrimmed=true -o "$OUT/simhelper"
fi
[ -x "$OUT/router/browserrouter" ] && [ -x "$OUT/simhelper/SimHelper" ] || { echo "Binaires absents de $OUT : relancer sans --skip-build" >&2; exit 2; }

# --- Compte jetable ---
WORK=$(mktemp -d "${TMPDIR:-/tmp}/browserrouter-e2e.XXXXXX")
export HOME=$WORK/home
export XDG_CONFIG_HOME=$HOME/.config XDG_DATA_HOME=$HOME/.local/share XDG_CACHE_HOME=$HOME/.cache
export XDG_CONFIG_DIRS=$WORK/etc/xdg
export XDG_DATA_DIRS=$WORK/share
if [ "$ALL_USERS" = 1 ]; then XDG_DATA_DIRS=$WORK/share:/usr/local/share; fi
export DISPLAY=${DISPLAY:-:99}
unset BROWSER XDG_CURRENT_DESKTOP DESKTOP_SESSION KDE_FULL_SESSION GNOME_DESKTOP_SESSION_ID WAYLAND_DISPLAY
FAKEBIN=$WORK/fakebin
CALLERS=$WORK/callers
export PATH=$HOME/.local/bin:$FAKEBIN:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
export FAKECHROME_LOG=$RESULTS/fakebrowser.jsonl
DATA_DIR=$XDG_CONFIG_HOME/BrowserRouter
mkdir -p "$HOME" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_DIRS" "$WORK/share/applications" "$FAKEBIN" "$CALLERS"
: > "$FAKECHROME_LOG"

for name in google-chrome microsoft-edge firefox; do cp "$OUT/simhelper/SimHelper" "$FAKEBIN/$name"; done
while read -r caller; do cp "$OUT/simhelper/SimHelper" "$CALLERS/$caller"; done < <(jq -r '.callers[]' "$SCENARIO")
# Autre navigateur installé : celui que install.sh --uninstall remet par défaut.
cat > "$WORK/share/applications/fakefox.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Fakefox
Exec=$FAKEBIN/firefox %u
MimeType=text/html;x-scheme-handler/http;x-scheme-handler/https;
EOF

INSTALL_FLAGS=()
if [ "$ALL_USERS" = 1 ]; then
    INSTALL_FLAGS=(--all-users)
    ROUTER=/usr/local/bin/browserrouter
    DESKTOP_FILE=/usr/local/share/applications/browserrouter.desktop
else
    ROUTER=$HOME/.local/bin/browserrouter
    DESKTOP_FILE=$XDG_DATA_HOME/applications/browserrouter.desktop
fi

REPORT=$RESULTS/report.txt
: > "$REPORT"
PASSED=0 FAILED=0 SKIPPED=0
ERRORS=()
result() { # nom, détail
    if [ ${#ERRORS[@]} -eq 0 ]; then
        echo "PASS  $1  $2" | tee -a "$REPORT"; PASSED=$((PASSED + 1))
    else
        local joined; joined=$(printf '%s; ' "${ERRORS[@]}")
        echo "FAIL  $1  ${joined%; }" | tee -a "$REPORT"; FAILED=$((FAILED + 1))
    fi
    ERRORS=()
}
fail() { ERRORS+=("$1"); }

# Garde vie privée : rien d'autre que config.json dans le dossier de config.
check_privacy() {
    local unexpected
    [ -d "$DATA_DIR" ] || return 0
    unexpected=$(find "$DATA_DIR" -type f ! -name config.json 2>/dev/null | xargs -r -n1 basename | tr '\n' ' ')
    [ -z "$unexpected" ] || fail "files written in $DATA_DIR: $unexpected"
}

# --- 1. Installation ---
# --no-default d'abord : enregistré, mais aucun choix de navigateur écrit (même quand BrowserRouter est le seul
# .desktop qui déclare http/https, donc le défaut implicite).
"$ROOT/build/install.sh" --binary "$OUT/router/browserrouter" --no-default "${INSTALL_FLAGS[@]}" > "$RESULTS/install-no-default.txt" 2>&1 \
    || fail "install.sh --no-default failed (see install-no-default.txt)"
[ ! -e "$XDG_CONFIG_HOME/mimeapps.list" ] || fail "--no-default wrote $XDG_CONFIG_HOME/mimeapps.list"
result install-no-default "mimeapps.list untouched"

"$ROOT/build/install.sh" --binary "$OUT/router/browserrouter" --yes "${INSTALL_FLAGS[@]}" > "$RESULTS/install.txt" 2>&1 \
    || fail "install.sh failed (see install.txt)"
[ -x "$ROUTER" ] || fail "$ROUTER missing"
# Sortie du routeur et du script dans le même fichier, dans l'ordre (write(2), pas d'écrasement).
grep -q "^== Installation" "$RESULTS/install.txt" && grep -q "^BrowserRouter enregistré" "$RESULTS/install.txt" \
    && grep -q "^  Fichier  : " "$RESULTS/install.txt" || fail "install.txt: router output overwritten"
if [ -f "$DESKTOP_FILE" ]; then
    grep -qxF "Exec=$ROUTER %u" "$DESKTOP_FILE" || fail "Exec line: $(grep '^Exec=' "$DESKTOP_FILE")"
    grep -qxF "MimeType=x-scheme-handler/http;x-scheme-handler/https;" "$DESKTOP_FILE" || fail "MimeType line"
else
    fail "$DESKTOP_FILE missing"
fi
DEFAULT=$(xdg-settings get default-web-browser 2>/dev/null || true)
[ "$DEFAULT" = browserrouter.desktop ] || fail "xdg-settings get default-web-browser = '$DEFAULT'"
for mime in x-scheme-handler/http x-scheme-handler/https; do # choix explicite, pas un repli de xdg-mime
    grep -qE "^$mime=browserrouter\.desktop;?\$" "$XDG_CONFIG_HOME/mimeapps.list" 2>/dev/null || fail "$mime not set in mimeapps.list"
done
[ "$(xdg-mime query default text/html 2>/dev/null || true)" != browserrouter.desktop ] || fail "text/html associated"
check_privacy
result install "default-web-browser=$DEFAULT"

# --- 2. Cas ---
mkdir -p "$DATA_DIR"
jq '.config' "$SCENARIO" | sed "s|{{FAKEBIN}}|$FAKEBIN|g" > "$DATA_DIR/config.json"
cp "$DATA_DIR/config.json" "$RESULTS/config.json"
HAS_GIO=0
command -v gio >/dev/null && HAS_GIO=1
# KDE : xdg-open appelle kde-open5 (Plasma 5) ou kde-open (Plasma 6) selon KDE_SESSION_VERSION.
KDE_VERSION=""
if command -v kde-open5 >/dev/null; then KDE_VERSION=5; elif command -v kde-open >/dev/null; then KDE_VERSION=6; fi
# KDE ne connaît que les applications d'un menu XDG, fourni par le bureau (absent de ce compte jetable).
mkdir -p "$XDG_CONFIG_DIRS/menus"
cat > "$XDG_CONFIG_DIRS/menus/applications.menu" <<EOF
<!DOCTYPE Menu PUBLIC "-//freedesktop//DTD Menu 1.0//EN" "http://www.freedesktop.org/standards/menu-spec/1.0/menu.dtd">
<Menu><Name>Applications</Name><DefaultAppDirs/><DefaultDirectoryDirs/><Include><All/></Include></Menu>
EOF
cp "$XDG_CONFIG_DIRS/menus/applications.menu" "$XDG_CONFIG_DIRS/menus/kf5-applications.menu"   # nom selon la version de KDE
USER_BUS=/run/user/$(id -u)/bus
kde_session() { # private|systemd, commande... : session KDE sans écran ; /usr/share pour la base MIME et les services de KDE
    # private : bus D-Bus sans systemd, kde-open lance le routeur lui-même. systemd : bus de l'utilisateur, comme
    # dans une vraie session Plasma, où KDE confie le lancement à systemd --user.
    local run=(dbus-run-session --)
    [ "$1" = systemd ] && run=(env "DBUS_SESSION_BUS_ADDRESS=unix:path=$USER_BUS" "XDG_RUNTIME_DIR=${USER_BUS%/bus}")
    shift
    env XDG_CURRENT_DESKTOP=KDE KDE_FULL_SESSION=true KDE_SESSION_VERSION="$KDE_VERSION" QT_QPA_PLATFORM=offscreen \
        XDG_DATA_DIRS="$XDG_DATA_DIRS:/usr/share" "${run[@]}" "$@"
}

line_count() { wc -l < "$FAKECHROME_LOG"; }

# Arguments reçus par le faux navigateur : profil, navigation privée, URL en dernier.
check_browser_args() { # exe, url, attendu-navigateur, attendu-profil (vide = aucun), attendu-privé (0/1), args...
    local exe=$1 url=$2 want_exe=$3 want_profile=$4 want_private=$5
    shift 5
    local args=("$@") n=$# i profile="" private=0 url_flag
    [ "$exe" = "$want_exe" ] || fail "browser: expected $want_exe, got $exe"
    if [ "$exe" = firefox ]; then
        for ((i = 0; i < n; i++)); do
            [ "${args[i]}" = -P ] && profile=${args[i + 1]:-}
            [ "${args[i]}" = -private-window ] && private=1
        done
        url_flag=-url
        [ $private = 1 ] && url_flag=-private-window
        # Le vrai Firefox quitte (code 127) si -osint n'est pas le premier argument : jamais avec -P.
        if [ $private = 0 ] && [ -z "$profile" ]; then
            [ "${args[0]:-}" = -osint ] || fail "-osint must be the first argument"
        elif printf '%s\n' "${args[@]}" | grep -qxF -- -osint; then fail "unexpected -osint"; fi
        if [ $n -lt 2 ] || [ "${args[n - 2]}" != "$url_flag" ]; then fail "$url_flag must be the second to last argument"
        elif [ "${args[n - 1]}" != "$url" ]; then fail "url changed: '${args[n - 1]}'"; fi
    else
        local private_flag=--incognito
        [ "$exe" = microsoft-edge ] && private_flag=--inprivate
        for ((i = 0; i < n; i++)); do
            case "${args[i]}" in --profile-directory=*) profile=${args[i]#--profile-directory=} ;; esac
            [ "${args[i]}" = "$private_flag" ] && private=1
        done
        if [ $n -lt 2 ] || [ "${args[n - 2]}" != --single-argument ]; then fail "--single-argument must be the second to last argument"
        elif [ "${args[n - 1]}" != "$url" ]; then fail "url changed: '${args[n - 1]}'"; fi
    fi
    [ "$profile" = "$want_profile" ] || fail "profile: expected '${want_profile:-(none)}', got '${profile:-(none)}'"
    [ "$private" = "$want_private" ] || fail "private window: expected $want_private, got $private"
    PROFILE_SEEN=${profile:-(none)}
}

while IFS= read -r case_json; do
    get() { jq -r "$1 // empty" <<< "$case_json"; }
    name=$(get .name) mode=$(get .mode) caller=$(get .caller) url=$(get .url)
    if [ -n "$(get .skip)" ]; then
        echo "SKIP  $name  ($(get .skip))" | tee -a "$REPORT"; SKIPPED=$((SKIPPED + 1)); continue
    fi
    want_exe=$(get .expectBrowser); want_exe=${want_exe:-google-chrome}
    want_profile=$(get .expectProfile)
    want_private=0
    [ "$(jq -r '.expectIncognito // false' <<< "$case_json")" = true ] && want_private=1

    if [ "$mode" = dryrun ]; then
        before=$(line_count)
        output=$("$ROUTER" --test "$url" 2>&1 || true)
        printf '%s\n' "$output" > "$RESULTS/$name.txt"
        grep -qE "^Profil +: ${want_profile:-\(aucun\)}\$" <<< "$output" || fail "--test output does not show profile '${want_profile:-(aucun)}'"
        sleep 0.5
        [ "$(line_count)" = "$before" ] || fail "--test started a browser"
        check_privacy
        result "$name" "profile=${want_profile:-(none)}"
        continue
    fi
    if [ "$mode" = gio ] && [ $HAS_GIO = 0 ]; then
        echo "SKIP  $name  (gio absent)" | tee -a "$REPORT"; SKIPPED=$((SKIPPED + 1)); continue
    fi

    case "$mode" in kde*)
        missing=""
        [ -n "$KDE_VERSION" ] || missing="kde-open absent"
        [ "$mode" != kde ] || command -v dbus-run-session >/dev/null || missing="dbus-run-session absent"
        [ "$mode" != kde-systemd ] || [ -S "$USER_BUS" ] || missing="pas de session systemd --user"
        if [ -n "$missing" ]; then
            echo "SKIP  $name  ($missing)" | tee -a "$REPORT"; SKIPPED=$((SKIPPED + 1)); continue
        fi ;;
    esac

    before=$(line_count)
    case "$mode" in
        exec) "$CALLERS/$caller" call --exec "$ROUTER" "$url" ;;
        sh) "$CALLERS/$caller" call --sh "$ROUTER" "$url" ;;
        xdg-open) "$CALLERS/$caller" call --xdg-open "$url" ;;
        gio) XDG_CURRENT_DESKTOP=GNOME "$CALLERS/$caller" call --xdg-open "$url" ;;
        kde-systemd) kde_session systemd "$CALLERS/$caller" call --xdg-open "$url" ;;
        kde) kde_session private "$CALLERS/$caller" call --xdg-open "$url" ;;
        *) echo "mode inconnu '$mode' ($name)" >&2; exit 2 ;;
    esac > "$RESULTS/$name.txt" 2>&1 || true

    entry=""
    for _ in $(seq 50); do
        if [ "$(line_count)" -gt "$before" ]; then entry=$(tail -n 1 "$FAKECHROME_LOG"); break; fi
        sleep 0.2
    done
    PROFILE_SEEN="" exe="" note=""
    if [ -z "$entry" ]; then
        fail "fake browser was not started"
    else
        exe=$(jq -r '.exe | split("/") | last' <<< "$entry")
        mapfile -t browser_args < <(jq -r '.args[]' <<< "$entry")
        # KDE : selon sa version, le parent du routeur est systemd, ou kde-open qui se ferme aussitôt. Appelant alors
        # inconnu : seule la cible par défaut est acceptée en plus, et le rapport le dit.
        lost=$(get .expectProfileIfCallerLost)
        if [ -n "$lost" ] && printf '%s\n' "${browser_args[@]}" | grep -qxF -- "--profile-directory=$lost"; then
            want_profile=$lost note=" (caller lost)"
        fi
        check_browser_args "$exe" "$url" "$want_exe" "$want_profile" "$want_private" "${browser_args[@]}"
    fi
    check_privacy
    result "$name" "$mode ${exe:-} profile=$PROFILE_SEEN$note"
done < <(jq -c '.cases[]' "$SCENARIO")

# Chrome et Edge installés mais impossibles à lancer (format d'exécutable invalide) : tout autre navigateur installé
# doit recevoir le lien, sans profil. Même chemin de code qu'une machine où seul Firefox est installé.
mkdir -p "$WORK/broken"
for name in google-chrome microsoft-edge; do
    mv "$FAKEBIN/$name" "$WORK/broken/"
    printf '\177broken' > "$FAKEBIN/$name"; chmod +x "$FAKEBIN/$name"
done
U="https://example.com/only-firefox-works?a=1&b=2"
before=$(line_count)
"$CALLERS/Postman" call --exec "$ROUTER" "$U" > "$RESULTS/fallback-any-installed-browser.txt" 2>&1 || true
for _ in $(seq 50); do [ "$(line_count)" -gt "$before" ] && break; sleep 0.2; done
if [ "$(line_count)" -gt "$before" ]; then
    mapfile -t browser_args < <(tail -n 1 "$FAKECHROME_LOG" | jq -r '.args[]')
    check_browser_args "$(tail -n 1 "$FAKECHROME_LOG" | jq -r '.exe | split("/") | last')" "$U" firefox "" 0 "${browser_args[@]}"
else
    fail "click lost: no browser was started"
fi
check_privacy
result fallback-any-installed-browser "firefox"
for name in google-chrome microsoft-edge; do mv -f "$WORK/broken/$name" "$FAKEBIN/$name"; done

# --- 3. Menu contextuel des gestionnaires de fichiers ---
SERVICE_MENU=$XDG_DATA_HOME/kio/servicemenus/browserrouter.desktop
SCRIPTS=$XDG_DATA_HOME/nautilus/scripts
for manager in dolphin nautilus; do printf '#!/bin/sh\nexit 0\n' > "$FAKEBIN/$manager"; chmod +x "$FAKEBIN/$manager"; done
mkdir -p "$XDG_CONFIG_HOME/google-chrome" "$SCRIPTS" "$WORK/apps"
echo '{"profile":{"info_cache":{"Profile 2":{"name":"Travail"}}}}' > "$XDG_CONFIG_HOME/google-chrome/Local State"
printf '#!/bin/sh\necho mine\n' > "$SCRIPTS/my-script"; chmod +x "$SCRIPTS/my-script"
cp "$OUT/simhelper/SimHelper" "$CALLERS/Insomnia"
cat > "$WORK/apps/insomnia.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Insomnia
Exec=env ELECTRON_OZONE=1 $CALLERS/Insomnia %U
EOF

"$ROUTER" --add-context-menu > "$RESULTS/context-menu.txt" 2>&1 || fail "--add-context-menu failed (see context-menu.txt)"
PROFILE_SCRIPT="$SCRIPTS/BrowserRouter/Chrome/Profile 2 (Travail)"
if [ -f "$SERVICE_MENU" ]; then
    [ -x "$SERVICE_MENU" ] || fail "service menu not executable"
    grep -qxF "X-KDE-Submenu=BrowserRouter" "$SERVICE_MENU" || fail "X-KDE-Submenu missing"
    grep -qxF "Exec=$ROUTER --set-app %f chrome --profile \"Profile 2\"" "$SERVICE_MENU" || fail "Dolphin Exec line for Profile 2 missing"
else
    fail "$SERVICE_MENU missing"
fi
[ -x "$PROFILE_SCRIPT" ] || fail "Nautilus script missing: $PROFILE_SCRIPT"
[ -x "$SCRIPTS/BrowserRouter/Aucune règle (cible par défaut)" ] || fail "Nautilus 'no rule' script missing"
result context-menu-add "$(find "$SCRIPTS/BrowserRouter" -type f | wc -l) Nautilus script(s) + Dolphin service menu"

# Clic dans Nautilus : le script reçoit le fichier sélectionné, relatif au dossier courant.
(cd "$WORK/apps" && "$PROFILE_SCRIPT" insomnia.desktop) > "$RESULTS/context-menu-set-app.txt" 2>&1 || fail "Nautilus script failed"
rule=$(jq -c '.rules[] | select(.process == "Insomnia")' "$DATA_DIR/config.json" 2>/dev/null || true)
[ "$rule" = '{"process":"Insomnia","browser":"chrome","profile":"Profile 2"}' ] || fail "rule written: '$rule'"
before=$(line_count)
"$CALLERS/Insomnia" call --xdg-open "https://example.com/insomnia" > "$RESULTS/context-menu-click.txt" 2>&1 || true
entry=""
for _ in $(seq 50); do
    if [ "$(line_count)" -gt "$before" ]; then entry=$(tail -n 1 "$FAKECHROME_LOG"); break; fi
    sleep 0.2
done
if [ -z "$entry" ]; then
    fail "fake browser was not started"
else
    mapfile -t browser_args < <(jq -r '.args[]' <<< "$entry")
    check_browser_args "$(jq -r '.exe | split("/") | last' <<< "$entry")" "https://example.com/insomnia" google-chrome "Profile 2" 0 "${browser_args[@]}"
fi
check_privacy
result context-menu-nautilus-desktop-launcher "rule=$rule"

# Action « Aucune règle » de Dolphin : sa ligne Exec, %f remplacé par le fichier (chemins sans caractère réservé).
exec_line=$(awk '/^Name=Aucune règle/ { found = 1 } found && /^Exec=/ { sub(/^Exec=/, ""); print; exit }' "$SERVICE_MENU" 2>/dev/null || true)
read -ra words <<< "$exec_line"
for i in "${!words[@]}"; do [ "${words[i]}" = %f ] && words[i]=$WORK/apps/insomnia.desktop; done
if [ ${#words[@]} -gt 0 ]; then "${words[@]}" || fail "Dolphin action failed: $exec_line"; else fail "Dolphin 'no rule' action missing"; fi
[ -z "$(jq -c '.rules[] | select(.process == "Insomnia")' "$DATA_DIR/config.json" 2>/dev/null)" ] || fail "rule not removed by --none"
result context-menu-dolphin-no-rule "$exec_line"

"$ROUTER" --remove-context-menu > "$RESULTS/context-menu-remove.txt" 2>&1 || fail "--remove-context-menu failed"
[ ! -e "$SERVICE_MENU" ] || fail "$SERVICE_MENU still present"
[ ! -e "$SCRIPTS/BrowserRouter" ] || fail "$SCRIPTS/BrowserRouter still present"
[ -x "$SCRIPTS/my-script" ] || fail "user script removed"
result context-menu-remove "user script kept"
"$ROUTER" --add-context-menu > /dev/null 2>&1 || fail "--add-context-menu (before uninstall) failed"

# --- 4. Désinstallation ---
"$ROOT/build/install.sh" --uninstall --yes "${INSTALL_FLAGS[@]}" > "$RESULTS/uninstall.txt" 2>&1 \
    || fail "install.sh --uninstall failed (see uninstall.txt)"
[ ! -e "$ROUTER" ] || fail "$ROUTER still present"
[ ! -e "$DESKTOP_FILE" ] || fail "$DESKTOP_FILE still present"
[ ! -e "$SERVICE_MENU" ] && [ ! -e "$SCRIPTS/BrowserRouter" ] || fail "context menu still present after uninstall"
left=$(grep -rlF browserrouter.desktop "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" 2>/dev/null || true)
[ -z "$left" ] || fail "browserrouter.desktop still mentioned in: $left"
DEFAULT=$(xdg-settings get default-web-browser 2>/dev/null || true)
[ "$DEFAULT" = fakefox.desktop ] || fail "default browser after uninstall: '$DEFAULT'"
[ -f "$DATA_DIR/config.json" ] || fail "config.json removed"
check_privacy
result uninstall "default-web-browser=$DEFAULT"

echo "Résultat : $PASSED réussi(s), $FAILED échec(s), $SKIPPED ignoré(s). Rapport : $REPORT" | tee -a "$REPORT"
if [ "$KEEP" = 1 ] || [ "$FAILED" -gt 0 ]; then
    echo "Compte jetable conservé : $WORK"
else
    rm -rf "$WORK"
fi
[ "$FAILED" = 0 ]
