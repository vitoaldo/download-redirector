#!/usr/bin/env bash
set -euo pipefail

NO_AUTOSTART=0

usage() {
    cat <<'EOF'
Uso: ./install.sh [--no-autostart] [-h|--help]

Instala o Download Redirector no escopo do usuário (sem sudo):
  - Binários:  ~/.local/lib/download-redirector/
  - Comando:   ~/.local/bin/download-redirector
  - Atalho:    ~/.local/share/applications/download-redirector.desktop
  - Autostart: ~/.config/autostart/download-redirector.desktop (padrão)

Opções:
  --no-autostart  Não configura inicialização automática com a sessão
  -h, --help      Exibe esta ajuda
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --no-autostart)
            NO_AUTOSTART=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Erro: opção desconhecida: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
SRC_APP_DIR="$SCRIPT_DIR/app"
SRC_BIN="$SRC_APP_DIR/download-redirector"

if [[ ! -f "$SRC_BIN" ]]; then
    echo "Erro: binário não encontrado em '$SRC_BIN'. Execute a partir da pasta extraída do pacote." >&2
    exit 1
fi

if [[ -z "${HOME:-}" || "$HOME" != /* ]]; then
    echo "Erro: variável HOME ausente ou não absoluta." >&2
    exit 1
fi

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
CONFIG_HOME="${XDG_CONFIG_HOME:-$HOME/.config}"
STATE_HOME="${XDG_STATE_HOME:-$HOME/.local/state}"

LIB_DIR="$HOME/.local/lib/download-redirector"
BIN_DIR="$HOME/.local/bin"
BIN_LINK="$BIN_DIR/download-redirector"
APP_DESKTOP="$DATA_HOME/applications/download-redirector.desktop"
AUTOSTART_DESKTOP="$CONFIG_HOME/autostart/download-redirector.desktop"
ICON_SVG="$DATA_HOME/icons/hicolor/scalable/apps/download-redirector.svg"
ICON_PNG="$DATA_HOME/icons/hicolor/128x128/apps/download-redirector.png"
LOCK_FILE="$STATE_HOME/download-redirector/app.lock"

stop_running_instance() {
    [[ -f "$LOCK_FILE" ]] || return 0

    local pid
    IFS= read -r pid < "$LOCK_FILE" || return 0
    pid="${pid//$'\r'/}"
    [[ "$pid" =~ ^[0-9]+$ ]] || return 0
    [[ "$pid" -gt 1 && "$pid" -ne $$ ]] || return 0
    kill -0 "$pid" 2>/dev/null || return 0

    local exe cmd
    exe="$(readlink -f "/proc/$pid/exe" 2>/dev/null || true)"
    cmd="$(tr '\0' ' ' < "/proc/$pid/cmdline" 2>/dev/null || true)"
    if [[ "$exe" != */download-redirector && "$exe" != */download-redirector" (deleted)" && ! ( "$exe" == */dotnet && "$cmd" == *download-redirector.dll* ) ]]; then
        return 0
    fi

    echo "Encerrando instância em execução (PID $pid)..."
    kill -TERM "$pid" 2>/dev/null || true
    local i
    for i in $(seq 1 50); do
        kill -0 "$pid" 2>/dev/null || return 0
        sleep 0.1
    done

    echo "Aviso: processo $pid não encerrou em 5 s; forçando encerramento." >&2
    kill -KILL "$pid" 2>/dev/null || true
}

format_desktop_exec() {
    local p="$1"
    p="${p//%/%%}"
    if [[ "$p" == *[[:space:]\"\'\\\`\$]* ]]; then
        p="${p//\\/\\\\}"
        p="${p//\"/\\\"}"
        p="${p//\$/\\\$}"
        p="${p//\`/\\\`}"
        printf '"%s"' "$p"
    else
        printf '%s' "$p"
    fi
}

STAGE_DIR=""
cleanup() {
    if [[ -n "$STAGE_DIR" && -d "$STAGE_DIR" ]]; then
        rm -rf "$STAGE_DIR"
    fi
}
trap cleanup EXIT

stop_running_instance

mkdir -p "$(dirname "$LIB_DIR")" "$BIN_DIR" "$DATA_HOME/applications" "$(dirname "$ICON_SVG")" "$(dirname "$ICON_PNG")"

STAGE_DIR="${LIB_DIR}.staging.$$"
mkdir -p "$STAGE_DIR"
cp -a "$SRC_APP_DIR/." "$STAGE_DIR/"
chmod 0755 "$STAGE_DIR/download-redirector"

if [[ -f "$SCRIPT_DIR/uninstall.sh" ]]; then
    install -m 0755 "$SCRIPT_DIR/uninstall.sh" "$STAGE_DIR/uninstall.sh"
fi
if [[ -f "$SCRIPT_DIR/LICENSE" ]]; then
    install -m 0644 "$SCRIPT_DIR/LICENSE" "$STAGE_DIR/LICENSE"
fi
if [[ -f "$SCRIPT_DIR/VERSION" ]]; then
    install -m 0644 "$SCRIPT_DIR/VERSION" "$STAGE_DIR/VERSION"
fi

rm -rf "$LIB_DIR"
mv "$STAGE_DIR" "$LIB_DIR"
STAGE_DIR=""

ln -sfn "$LIB_DIR/download-redirector" "$BIN_LINK"

if [[ -f "$SCRIPT_DIR/icons/download-redirector.svg" ]]; then
    install -m 0644 "$SCRIPT_DIR/icons/download-redirector.svg" "$ICON_SVG"
fi
if [[ -f "$SCRIPT_DIR/icons/download-redirector.png" ]]; then
    install -m 0644 "$SCRIPT_DIR/icons/download-redirector.png" "$ICON_PNG"
fi

EXEC_LINE="$(format_desktop_exec "$BIN_LINK")"
cat > "$APP_DESKTOP" <<EOF
[Desktop Entry]
Type=Application
Version=1.0
Name=Download Redirector
GenericName=Organizador de Downloads
Comment=Organiza arquivos baixados automaticamente por extensão
Exec=$EXEC_LINE
Icon=download-redirector
Terminal=false
Categories=Utility;
StartupNotify=false
StartupWMClass=download-redirector
EOF
chmod 0644 "$APP_DESKTOP"

if [[ "$NO_AUTOSTART" -eq 0 ]]; then
    mkdir -p "$CONFIG_HOME/autostart"
    install -m 0644 "$APP_DESKTOP" "$AUTOSTART_DESKTOP"
else
    rm -f "$AUTOSTART_DESKTOP"
fi

if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q "$DATA_HOME/applications" 2>/dev/null || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t -f "$DATA_HOME/icons/hicolor" 2>/dev/null || true
fi

echo "Download Redirector instalado em: $LIB_DIR"
echo "Comando: $BIN_LINK"
if [[ "$NO_AUTOSTART" -eq 0 ]]; then
    echo "Autostart ativado em: $AUTOSTART_DESKTOP"
else
    echo "Autostart desativado (--no-autostart)."
fi
echo "Para desinstalar: $LIB_DIR/uninstall.sh"

case ":${PATH:-}:" in
    *":$BIN_DIR:"*) ;;
    *)
        echo "Nota: '$BIN_DIR' não está no seu PATH atual; você pode abrir pelo menu de aplicativos ou usar o caminho completo '$BIN_LINK'."
        ;;
esac
