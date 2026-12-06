#!/usr/bin/env bash
set -euo pipefail

PURGE=0

usage() {
    cat <<'EOF'
Uso: ./uninstall.sh [--purge] [-h|--help]

Remove o Download Redirector instalado no escopo do usuário.
Por padrão, preserva as configurações (~/.config/download-redirector)
e os logs/estado (~/.local/state/download-redirector).

Opções:
  --purge     Remove também configurações e logs/estado do usuário
  -h, --help  Exibe esta ajuda
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --purge)
            PURGE=1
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

if [[ -z "${HOME:-}" || "$HOME" != /* ]]; then
    echo "Erro: variável HOME ausente ou não absoluta." >&2
    exit 1
fi

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
CONFIG_HOME="${XDG_CONFIG_HOME:-$HOME/.config}"
STATE_HOME="${XDG_STATE_HOME:-$HOME/.local/state}"

LIB_DIR="$HOME/.local/lib/download-redirector"
BIN_LINK="$HOME/.local/bin/download-redirector"
APP_DESKTOP="$DATA_HOME/applications/download-redirector.desktop"
AUTOSTART_DESKTOP="$CONFIG_HOME/autostart/download-redirector.desktop"
ICON_SVG="$DATA_HOME/icons/hicolor/scalable/apps/download-redirector.svg"
ICON_PNG="$DATA_HOME/icons/hicolor/128x128/apps/download-redirector.png"
CONFIG_DIR="$CONFIG_HOME/download-redirector"
STATE_DIR="$STATE_HOME/download-redirector"
LOCK_FILE="$STATE_DIR/app.lock"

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

stop_running_instance

rm -f "$BIN_LINK" "$APP_DESKTOP" "$AUTOSTART_DESKTOP" "$ICON_SVG" "$ICON_PNG"
rm -rf "$LIB_DIR"

if [[ "$PURGE" -eq 1 ]]; then
    rm -rf "$CONFIG_DIR" "$STATE_DIR"
fi

if command -v update-desktop-database >/dev/null 2>&1 && [[ -d "$DATA_HOME/applications" ]]; then
    update-desktop-database -q "$DATA_HOME/applications" 2>/dev/null || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1 && [[ -d "$DATA_HOME/icons/hicolor" ]]; then
    gtk-update-icon-cache -q -t -f "$DATA_HOME/icons/hicolor" 2>/dev/null || true
fi

echo "Download Redirector removido."
if [[ "$PURGE" -eq 1 ]]; then
    echo "Configurações e estado também removidos (--purge)."
else
    echo "Configurações preservadas em: $CONFIG_DIR (use --purge para remover também)."
fi
