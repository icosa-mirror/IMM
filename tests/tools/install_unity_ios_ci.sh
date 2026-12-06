#!/usr/bin/env bash
set -euo pipefail

version="${1:?expected Unity editor version}"
editor_root=/Applications/Unity/Hub/Editor
editor_dir="$editor_root/$version"
editor="$editor_dir/Unity.app/Contents/MacOS/Unity"

has_ios_support() {
  [[ -x "$editor" ]] &&
    { [[ -d "$editor_dir/PlaybackEngines/iOSSupport" ]] ||
      [[ -d "$editor_dir/Unity.app/Contents/PlaybackEngines/iOSSupport" ]]; }
}

if ! has_ios_support; then
  # GameCI still builds and activates Unity. Its legacy Hub installer no longer works.
  if ! command -v unity >/dev/null 2>&1; then
    brew install --cask unity-cli
  fi
  if [[ ! -d "$editor_root" ]]; then
    sudo install -d -o "$(id -un)" -g "$(id -gn)" "$editor_root"
  fi
  unity install-path --set "$editor_root"
  if [[ -x "$editor" ]]; then
    unity install-modules --editor-version "$version" --module ios --non-interactive --yes --accept-eula
  else
    unity install "$version" --architecture arm64 --module ios --child-modules --non-interactive --yes --accept-eula
  fi
fi

if ! has_ios_support; then
  printf '%s\n' "Unity $version and iOS Build Support are required at $editor_dir" >&2
  exit 1
fi
