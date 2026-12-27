#!/usr/bin/env bash
# Installe browserrouter sous Linux : commande dans le PATH + enregistrement comme navigateur (.desktop).
#
# macOS : passe la main à build/install-macos.sh (mêmes options).
#
# Par utilisateur (défaut, sans root) :
#   ~/.local/bin/browserrouter, puis "browserrouter --register"
#   (~/.local/share/applications/browserrouter.desktop, ou $XDG_DATA_HOME/applications).
# --all-users (sudo pour la copie et l'enregistrement) :
#   /usr/local/bin/browserrouter, puis "browserrouter --register --machine"
#   (/usr/local/share/applications/browserrouter.desktop) ; retire l'installation par utilisateur éventuelle,
#   dont le .desktop masquerait celui de la machine.
# Ensuite, après confirmation, BrowserRouter devient le navigateur par défaut de l'utilisateur, pour http et https
# seulement : xdg-mime default browserrouter.desktop x-scheme-handler/http x-scheme-handler/https.
# (xdg-settings set default-web-browser associerait aussi text/html : les fichiers .html passeraient par le routeur.)
#
# --uninstall : symétrique, ne retire que ses propres fichiers. Si BrowserRouter est le navigateur par défaut,
#   propose un autre navigateur installé, puis retire browserrouter.desktop de ~/.config/mimeapps.list.
#   La configuration (~/.config/BrowserRouter) est conservée.
#
# Binaire : publié en Native AOT (linux-x64 ou linux-arm64 ; SDK .NET 8, clang et zlib1g-dev), ou --binary <fichier>.
#
# Exemples :
#   build/install.sh
#   build/install.sh --all-users
#   build/install.sh --binary publish/aot-linux-x64/browserrouter --yes
#   build/install.sh --uninstall
set -euo pipefail

if [ "$(uname -s)" = Darwin ]; then
    exec "$(dirname "${BASH_SOURCE[0]}")/install-macos.sh" "$@"
fi

readonly DESKTOP_ID=browserrouter.desktop
readonly MIME_TYPES=(x-scheme-handler/http x-scheme-handler/https)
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

# Chemins XDG : une valeur relative est invalide et ignorée (spécification Base Directory).
xdg_dir() { case "${1:-}" in /*) echo "$1" ;; *) echo "$2" ;; esac; }
CONFIG_HOME=$(xdg_dir "${XDG_CONFIG_HOME:-}" "$HOME/.config")
DATA_HOME=$(xdg_dir "${XDG_DATA_HOME:-}" "$HOME/.local/share")
USER_BIN_DIR=$HOME/.local/bin
USER_DESKTOP=$DATA_HOME/applications/$DESKTOP_ID
MACHINE_BIN_DIR=/usr/local/bin
MACHINE_DESKTOP=/usr/local/share/applications/$DESKTOP_ID

SUDO=""
if [ "$ALL_USERS" = 1 ] && [ "$(id -u)" != 0 ]; then
    command -v sudo >/dev/null || die "--all-users demande sudo (ou de lancer ce script en root)"
    SUDO=sudo
fi
if [ "$ALL_USERS" = 1 ]; then BIN_DIR=$MACHINE_BIN_DIR; else BIN_DIR=$USER_BIN_DIR; fi
INSTALLED=$BIN_DIR/browserrouter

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

default_browser() {
    command -v xdg-mime >/dev/null || return 0
    xdg-mime query default x-scheme-handler/https 2>/dev/null || true
}

# Premier autre navigateur installé (un .desktop qui déclare x-scheme-handler/https), pour remplacer BrowserRouter.
other_browser() {
    local dirs dir file
    IFS=: read -r -a dirs <<< "$DATA_HOME:$(xdg_dir "${XDG_DATA_DIRS:-}" "/usr/local/share:/usr/share")"
    for dir in "${dirs[@]}"; do
        for file in "$dir"/applications/*.desktop; do
            [ -f "$file" ] && [ "$(basename "$file")" != "$DESKTOP_ID" ] || continue
            if grep -q '^MimeType=.*x-scheme-handler/https' "$file"; then
                basename "$file"
                return 0
            fi
        done
    done
}

publish() {
    local arch rid out
    arch=$(uname -m)
    case "$arch" in
        x86_64|amd64) rid=linux-x64 ;;
        aarch64|arm64) rid=linux-arm64 ;;
        *) die "architecture $arch non prise en charge (linux-x64, linux-arm64) : publier soi-même puis --binary" ;;
    esac
    command -v dotnet >/dev/null || die "SDK .NET 8 introuvable (https://dot.net), ou fournir un binaire avec --binary"
    command -v clang >/dev/null || die "Native AOT demande clang et zlib1g-dev (Debian / Ubuntu : sudo apt install clang zlib1g-dev)"
    out=$ROOT/publish/aot-$rid
    echo "== Publication Native AOT ($rid) -> $out"
    dotnet publish "$ROOT/src/BrowserRouter/BrowserRouter.csproj" -c Release -r "$rid" -p:PublishAot=true -o "$out"
    BINARY=$out/browserrouter
}

propose_default() {
    if [ "$(id -u)" = 0 ] && [ -n "${SUDO_USER:-}" ]; then
        echo "Lancé avec sudo : le navigateur par défaut est un réglage de chaque utilisateur, il n'est pas changé ici."
        echo "  $INSTALLED --register affiche la commande à lancer sans sudo."
        return 0
    fi
    if ! command -v xdg-mime >/dev/null; then
        echo "xdg-mime introuvable (paquet xdg-utils) : choisir BrowserRouter dans les paramètres du bureau."
        return 0
    fi
    local http https question
    http=$(xdg-mime query default x-scheme-handler/http 2>/dev/null || true)
    https=$(default_browser)
    if [ "$http" = "$DESKTOP_ID" ] && [ "$https" = "$DESKTOP_ID" ]; then
        # Peut n'être qu'implicite (seul .desktop qui déclare http/https, sans mimeapps.list) : gio n'en tient
        # pas compte. Le rendre explicite modifie mimeapps.list : seulement après confirmation.
        question="BrowserRouter est déjà le navigateur par défaut ; enregistrer ce choix (mimeapps.list) ?"
    else
        question="Choisir BrowserRouter comme navigateur par défaut (actuel : http=${http:-inconnu}, https=${https:-inconnu}) ?"
    fi
    # Toute écriture passe par confirm : --no-default n'écrit jamais rien.
    if confirm "$question"; then
        xdg-mime default "$DESKTOP_ID" "${MIME_TYPES[@]}"
        echo "Navigateur par défaut : $(default_browser)"
    else
        echo "Plus tard : xdg-mime default $DESKTOP_ID ${MIME_TYPES[*]}"
    fi
}

# Retire browserrouter.desktop des listes de mimeapps.list de l'utilisateur (seulement cette valeur ; une ligne
# vidée est supprimée). Fichier inchangé s'il ne le mentionne pas.
clean_mimeapps() {
    local file temp
    for file in "$CONFIG_HOME/mimeapps.list" "$DATA_HOME/applications/mimeapps.list"; do
        [ -f "$file" ] && grep -qF "$DESKTOP_ID" "$file" || continue
        temp=$(mktemp "$file.XXXXXX")
        awk -v id="$DESKTOP_ID" '
            /^[^#[][^=]*=/ {
                eq = index($0, "=")
                n = split(substr($0, eq + 1), parts, ";")
                found = 0; out = ""
                for (i = 1; i <= n; i++) {
                    if (parts[i] == id) { found = 1; continue }
                    if (parts[i] != "") out = out parts[i] ";"
                }
                if (!found) { print; next }
                if (out != "") print substr($0, 1, eq) out
                next
            }
            { print }' "$file" > "$temp"
        cat "$temp" > "$file"   # garde les droits et un éventuel lien symbolique
        rm -f "$temp"
        echo "$DESKTOP_ID retiré de $file"
    done
}

# Menu de clic droit de l'utilisateur (browserrouter --add-context-menu) : Dolphin ou Nautilus.
has_context_menu() {
    [ -e "$DATA_HOME/kio/servicemenus/browserrouter.desktop" ] || [ -d "$DATA_HOME/nautilus/scripts/BrowserRouter" ]
}

do_install() {
    if [ -z "$BINARY" ]; then publish; fi
    [ -f "$BINARY" ] && [ -x "$BINARY" ] || die "binaire introuvable ou non exécutable : $BINARY"

    echo "== Installation : $INSTALLED"
    $SUDO mkdir -p "$BIN_DIR"
    $SUDO install -m 0755 "$BINARY" "$INSTALLED"
    if [ "$ALL_USERS" = 1 ]; then
        $SUDO "$INSTALLED" --register --machine
        # Installation par utilisateur : son .desktop (même nom) masquerait celui de la machine.
        if [ -e "$USER_BIN_DIR/browserrouter" ] || [ -e "$USER_DESKTOP" ]; then
            echo "== Retrait de l'installation par utilisateur"
            local had_menu=0
            if has_context_menu; then had_menu=1; fi
            "$INSTALLED" --unregister   # retire aussi le menu, qui lançait l'ancien binaire
            rm -f "$USER_BIN_DIR/browserrouter"
            if [ "$had_menu" = 1 ]; then "$INSTALLED" --add-context-menu; fi
        fi
    else
        "$INSTALLED" --register
        case ":$PATH:" in
            *":$USER_BIN_DIR:"*) ;;
            *) echo "Note : $USER_BIN_DIR n'est pas dans le PATH ; l'ajouter pour taper browserrouter dans un terminal." ;;
        esac
        if [ -e "$MACHINE_DESKTOP" ]; then
            echo "Note : une installation machine existe aussi ; ce .desktop par utilisateur la masque pour ce compte."
        fi
    fi
    echo
    propose_default
}

do_uninstall() {
    if [ "$(default_browser)" = "$DESKTOP_ID" ]; then
        local other
        other=$(other_browser || true)
        if [ -n "$other" ] && confirm "BrowserRouter est le navigateur par défaut. Le remplacer par $other ?"; then
            xdg-mime default "$other" "${MIME_TYPES[@]}"
        elif [ -z "$other" ]; then
            echo "Aucun autre navigateur trouvé : en choisir un dans les paramètres du bureau."
        fi
    fi

    echo "== Désinstallation : $INSTALLED"
    if [ "$ALL_USERS" = 1 ]; then
        if [ -x "$INSTALLED" ]; then $SUDO "$INSTALLED" --unregister --machine; else $SUDO rm -f "$MACHINE_DESKTOP"; fi
        # Le menu est dans le compte de l'utilisateur (comme HKCU) : retiré sans sudo.
        if [ -z "${SUDO_USER:-}" ] && [ -x "$INSTALLED" ] && has_context_menu; then "$INSTALLED" --remove-context-menu; fi
    else
        if [ -x "$INSTALLED" ]; then "$INSTALLED" --unregister; else rm -f "$USER_DESKTOP"; fi
    fi
    $SUDO rm -f "$INSTALLED"
    if [ -z "${SUDO_USER:-}" ]; then clean_mimeapps; fi
    if [ "$ALL_USERS" = 0 ] && [ -e "$MACHINE_BIN_DIR/browserrouter" ]; then
        echo "Note : une installation machine reste ($MACHINE_BIN_DIR/browserrouter) : build/install.sh --all-users --uninstall"
    fi
    echo "Configuration conservée : $CONFIG_HOME/BrowserRouter"
}

if [ "$UNINSTALL" = 1 ]; then do_uninstall; else do_install; fi
