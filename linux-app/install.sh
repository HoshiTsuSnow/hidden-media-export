#!/bin/sh
# Install hidden-media-export into a local prefix and register a menu entry.
set -eu
cd "$(dirname "$0")"

PREFIX="${PREFIX:-$HOME/.local}"
BIN_DIR="$PREFIX/bin"
APP_DIR="$PREFIX/share/applications"

mkdir -p "$BIN_DIR" "$APP_DIR"
install -m 755 hidden-media-export.py "$BIN_DIR/hidden-media-export"
install -m 644 hidden-media-export.desktop "$APP_DIR/hidden-media-export.desktop"

echo "已安装：$BIN_DIR/hidden-media-export"
echo "应用菜单项：$APP_DIR/hidden-media-export.desktop"
echo
echo "如果 $BIN_DIR 不在 PATH 中，请加入 shell 配置："
echo "  export PATH=\"$BIN_DIR:\$PATH\""
