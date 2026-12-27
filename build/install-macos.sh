#!/usr/bin/env bash
# Installe BrowserRouter sous macOS : BrowserRouter.app + commande browserrouter dans le PATH.
# Lancé par build/install.sh, qui reconnaît le système.
#
# Par utilisateur (défaut) :
#   ~/Applications/BrowserRouter.app, et le lien ~/.local/bin/browserrouter.
# --all-users (sudo pour la copie) :
#   /Applications/BrowserRouter.app, et le lien /usr/local/bin/browserrouter ; retire l'installation par utilisateur
#   éventuelle, pour ne pas laisser deux applications du même identifiant.
# Ensuite, après confirmation, "browserrouter --register" demande à macOS de choisir BrowserRouter comme navigateur
# par défaut ; macOS affiche alors sa propre confirmation, à laquelle aucun script ne répond.
#
# --uninstall : symétrique, ne retire que ses propres fichiers. macOS revient à un autre navigateur.
#   La configuration (~/Library/Application Support/BrowserRouter) est conservée.
#
# Binaire : publié en Native AOT (osx-arm64 ou osx-x64 ; SDK .NET 8 et outils de ligne de commande Xcode), ou
# --binary <fichier>. Le bundle est signé ad hoc, sans notarisation : il est fait pour le Mac qui l'a construit.
#
# Exemples :
#   build/install.sh
#   build/install.sh --all-users
#   build/install.sh --binary publish/aot-osx-arm64/browserrouter --no-default
#   build/install.sh --uninstall
set -euo pipefail
# bash 3.2 (celui de macOS) : pas de mapfile, pas de tableau vide développé sous "set -u".

readonly BUNDLE_ID=io.github.benizz0.browserrouter
readonly APP_NAME=BrowserRouter.app
readonly LSREGISTER=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

usage() {
    sed -n '2,/^set -euo/p' "${BASH_SOURCE[0]}" | sed -e '$d' -e 's/^# \{0,1\}//'
    echo "Options : --all-users  --uninstall  --binary <fichier>  --yes (accepter)  --no-default (ne pas changer le navigateur par défaut)"
}

die() { echo "Erreur : $*" >&2; exit 1; }

ALL_USERS=0
UNINSTALL=0
BINARY=""
ANSWER=""   # yes | no | vide = demander
while [ $# -gt 0 ]; do
    case "$1" in
        --all-users) ALL_USERS=1 ;;
        --uninstall) UNINSTALL=1 ;;
        --binary) [ $# -ge 2 ] || die "--binary demande un fichier"; BINARY=$2; shift ;;
        --yes|-y) ANSWER=yes ;;
        --no-default) ANSWER=no ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; die "option inconnue : $1" ;;
    esac
    shift
done

[ "$(uname -s)" = Darwin ] || die "install-macos.sh : macOS seulement (Linux : build/install.sh)"

USER_APP=$HOME/Applications/$APP_NAME
USER_LINK=$HOME/.local/bin/browserrouter
MACHINE_APP=/Applications/$APP_NAME
MACHINE_LINK=/usr/local/bin/browserrouter
FINDER_ACTION=$HOME/Library/Services/BrowserRouter.workflow   # browserrouter --add-context-menu

# LaunchServices et le navigateur par défaut sont des réglages de l'utilisateur : jamais en root.
[ "$(id -u)" != 0 ] || die "à lancer sans sudo (--all-users le demande lui-même pour la copie)"
SUDO=""
if [ "$ALL_USERS" = 1 ]; then
    SUDO=sudo APP=$MACHINE_APP LINK=$MACHINE_LINK
else
    APP=$USER_APP LINK=$USER_LINK
fi

STAGING=""
cleanup() { if [ -n "$STAGING" ]; then rm -rf "$STAGING"; fi; }
trap cleanup EXIT

# Question oui/non ; --yes / --no-default y répondent, sans terminal la réponse est non.
confirm() {
    case "$ANSWER" in
        yes) echo "$1 oui (--yes)"; return 0 ;;
        no) echo "$1 non (--no-default)"; return 1 ;;
    esac
    [ -t 0 ] || { echo "$1 non (pas de terminal)"; return 1; }
    local reply
    read -r -p "$1 [o/N] " reply
    case "$reply" in [oOyY]*) return 0 ;; *) return 1 ;; esac
}

executable_of() { echo "$1/Contents/MacOS/browserrouter"; }

# Une application du même nom qui n'est pas la nôtre n'est ni remplacée ni supprimée.
check_ours() {
    [ -e "$1" ] || return 0
    local id
    id=$(/usr/libexec/PlistBuddy -c "Print :CFBundleIdentifier" "$1/Contents/Info.plist" 2>/dev/null || true)
    [ "$id" = "$BUNDLE_ID" ] || die "$1 n'est pas BrowserRouter (identifiant : ${id:-illisible}) : laissé tel quel"
}

# Seulement un lien vers l'application donnée.
is_our_link() { [ -L "$1" ] && [ "$(readlink "$1")" = "$(executable_of "$2")" ]; }

publish() {
    local rid out
    case "$(uname -m)" in
        arm64) rid=osx-arm64 ;;
        x86_64) rid=osx-x64 ;;
        *) die "architecture $(uname -m) non prise en charge (osx-arm64, osx-x64)" ;;
    esac
    command -v dotnet >/dev/null || die "SDK .NET 8 introuvable (https://dot.net), ou fournir un binaire avec --binary"
    xcode-select -p >/dev/null 2>&1 || die "Native AOT demande les outils de ligne de commande Xcode : xcode-select --install"
    out=$ROOT/publish/aot-$rid
    echo "== Publication Native AOT ($rid) -> $out"
    dotnet publish "$ROOT/src/BrowserRouter/BrowserRouter.csproj" -c Release -r "$rid" -p:PublishAot=true -o "$out"
    BINARY=$out/browserrouter
}

# docs/icon.png (256 x 256) -> .icns. Une icône manquante n'empêche pas d'installer.
make_icon() { # fichier .icns
    local set=$STAGING/BrowserRouter.iconset spec
    mkdir -p "$set"
    for spec in 16:16x16 32:16x16@2x 32:32x32 64:32x32@2x 128:128x128 256:128x128@2x 256:256x256; do
        sips -z "${spec%%:*}" "${spec%%:*}" "$ROOT/docs/icon.png" --out "$set/icon_${spec#*:}.png" >/dev/null || return 1
    done
    iconutil -c icns "$set" -o "$1"
}

# Assemblé dans un dossier temporaire : une seconde copie du bundle sur le disque pourrait être choisie par
# LaunchServices à la place de celle qui est installée.
assemble() {
    STAGING=$(mktemp -d "${TMPDIR:-/tmp}/browserrouter-install.XXXXXX")
    local app=$STAGING/$APP_NAME
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    install -m 0644 "$ROOT/build/macos/Info.plist" "$app/Contents/Info.plist"
    install -m 0755 "$BINARY" "$(executable_of "$app")"
    make_icon "$app/Contents/Resources/BrowserRouter.icns" || echo "Note : icône non générée, l'application garde l'icône par défaut."
    xattr -cr "$app"
    codesign --force --sign - "$app"
    codesign --verify --strict "$app"
}

remove_app() { # sudo ou vide, application, lien
    if is_our_link "$3" "$2"; then $1 rm -f "$3"; fi
    $1 rm -rf "$2"
}

do_install() {
    check_ours "$APP"
    if [ -e "$LINK" ] || [ -L "$LINK" ]; then
        is_our_link "$LINK" "$APP" || die "$LINK existe déjà et n'est pas un lien vers $APP : le retirer d'abord"
    fi
    if [ -z "$BINARY" ]; then publish; fi
    [ -f "$BINARY" ] && [ -x "$BINARY" ] || die "binaire introuvable ou non exécutable : $BINARY"
    assemble

    echo "== Installation : $APP"
    $SUDO mkdir -p "$(dirname "$APP")" "$(dirname "$LINK")"
    $SUDO rm -rf "$APP"
    $SUDO ditto "$STAGING/$APP_NAME" "$APP"
    $SUDO ln -sfn "$(executable_of "$APP")" "$LINK"
    "$LSREGISTER" -f "$APP"

    if [ "$ALL_USERS" = 1 ]; then
        if [ -e "$USER_APP" ]; then
            echo "== Retrait de l'installation par utilisateur"
            check_ours "$USER_APP"
            "$LSREGISTER" -u "$USER_APP" || true
            remove_app "" "$USER_APP" "$USER_LINK"
            # L'action rapide du Finder lançait l'ancien exécutable.
            if [ -e "$FINDER_ACTION" ]; then "$LINK" --add-context-menu || true; fi
        fi
    else
        case ":$PATH:" in
            *":$(dirname "$LINK"):"*) ;;
            *) echo "Note : $(dirname "$LINK") n'est pas dans le PATH ; l'ajouter pour taper browserrouter dans un terminal." ;;
        esac
        if [ -e "$MACHINE_APP" ]; then
            echo "Note : une installation pour tous existe aussi ($MACHINE_APP) : n'en garder qu'une."
        fi
    fi
    echo
    if confirm "Choisir BrowserRouter comme navigateur par défaut ?"; then
        "$LINK" --register
    else
        echo "Plus tard : $LINK --register"
    fi
}

do_uninstall() {
    check_ours "$APP"
    echo "== Désinstallation : $APP"
    if [ -x "$(executable_of "$APP")" ]; then
        "$(executable_of "$APP")" --unregister || true   # déjà retiré de LaunchServices : continuer
    fi
    remove_app "$SUDO" "$APP" "$LINK"
    if [ "$ALL_USERS" = 0 ] && [ -e "$MACHINE_APP" ]; then
        echo "Note : une installation pour tous reste ($MACHINE_APP) : build/install.sh --all-users --uninstall"
    fi
    echo "Configuration conservée : $HOME/Library/Application Support/BrowserRouter"
}

if [ "$UNINSTALL" = 1 ]; then do_uninstall; else do_install; fi
