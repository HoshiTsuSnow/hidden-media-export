#!/usr/bin/env bash
# Build a single-file executable with PyInstaller.
# Must run on Linux: PyInstaller cannot cross-compile from another OS.
set -euo pipefail
cd "$(dirname "$0")"

PY="${PYTHON:-python3}"

if ! command -v "$PY" >/dev/null 2>&1; then
  echo "找不到 $PY，请先安装 Python 3。" >&2
  exit 1
fi

if ! "$PY" -c "import PyInstaller" >/dev/null 2>&1; then
  echo "未检测到 PyInstaller，正在安装到用户目录..."
  "$PY" -m pip install --user --upgrade pyinstaller
fi

"$PY" -m PyInstaller \
  --onefile \
  --name hidden-media-export \
  --clean \
  --noconfirm \
  hidden-media-export.py

echo
echo "构建完成：$(pwd)/dist/hidden-media-export"
echo "复制到目标机器即可直接运行，无需安装 Python。"
