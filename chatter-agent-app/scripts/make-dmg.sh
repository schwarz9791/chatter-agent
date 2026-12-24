#!/usr/bin/env bash
# .app を、/Applications へのシンボリックリンクと並べて dmg に固める。開いてドラッグするだけで入れられるようにするため。
# ChatterAgent（build-release.sh）とマスコットの macOS 版（chatter-mascot/scripts/build.sh）で共有する。
#
#   make-dmg.sh <.app> <出力の .dmg>
set -euo pipefail
app="$1"
dmg="$2"
name="$(basename "$app" .app)"

stage="$(mktemp -d -t make-dmg)"
trap '/bin/rm -rf "$stage"' EXIT
# 拡張属性は入れない（zip と同じ）。
ditto --norsrc "$app" "$stage/$name.app"
# 封印が壊れたまま配ると、ダウンロードしたコピーは「壊れている」と扱われる。
codesign --verify --deep --strict "$stage/$name.app"
ln -s /Applications "$stage/Applications"
hdiutil create -volname "$name" -srcfolder "$stage" -format ULFO -ov -quiet "$dmg"
