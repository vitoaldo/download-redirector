#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 2 || $# -gt 3 ]]; then
    echo "Uso: $0 <diretorio_publish> <saida_tar_gz> [versao]" >&2
    exit 2
fi

PUBLISH_DIR="$1"
OUTPUT_TAR="$2"
VERSION="${3:-}"

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "$SCRIPT_DIR/.." && pwd)"

if [[ ! -f "$PUBLISH_DIR/download-redirector" ]]; then
    echo "Erro: binário '$PUBLISH_DIR/download-redirector' não encontrado." >&2
    exit 1
fi

if [[ -z "$VERSION" ]]; then
    VERSION="$("$PUBLISH_DIR/download-redirector" --version 2>/dev/null | awk '{print $2}' || true)"
    VERSION="${VERSION:-0.0.0}"
fi

STAGE_ROOT="$(mktemp -d)"
trap 'rm -rf "$STAGE_ROOT"' EXIT

PKG_DIR="$STAGE_ROOT/download-redirector"
mkdir -p "$PKG_DIR/app" "$PKG_DIR/icons"

cp -a "$PUBLISH_DIR/." "$PKG_DIR/app/"
rm -f "$PKG_DIR/app/"*.pdb "$PKG_DIR/app/"*.dbg
chmod 0755 "$PKG_DIR/app/download-redirector"

install -m 0755 "$SCRIPT_DIR/install.sh" "$PKG_DIR/install.sh"
install -m 0755 "$SCRIPT_DIR/uninstall.sh" "$PKG_DIR/uninstall.sh"
install -m 0644 "$REPO_ROOT/LICENSE" "$PKG_DIR/LICENSE"
install -m 0644 "$REPO_ROOT/logo.svg" "$PKG_DIR/icons/download-redirector.svg"
install -m 0644 "$REPO_ROOT/Assets/tray-icon.png" "$PKG_DIR/icons/download-redirector.png"
printf '%s\n' "$VERSION" > "$PKG_DIR/VERSION"

mkdir -p "$(dirname -- "$OUTPUT_TAR")"
tar -czf "$OUTPUT_TAR" -C "$STAGE_ROOT" download-redirector
echo "Pacote gerado: $OUTPUT_TAR (versão $VERSION)"
