#!/bin/sh
# Installs Imara on Linux or a Mac: the program into ~/.imara, and the extension into VS Code if you have it.
# Run it again to update. Nothing here needs sudo.
set -eu

main() {
  version=0.1.3
  from="https://github.com/nerdcules/Imara/releases/download/v$version"
  home="${IMARA_HOME:-${HOME:?}/.imara}"

  case "$(uname -s)-$(uname -m)" in
    Linux-x86_64) name=linux-x64 ;;
    Linux-aarch64 | Linux-arm64) name=linux-arm64 ;;
    Darwin-arm64) name=macos-arm64 ;;
    *) echo "There is no Imara package for $(uname -s) $(uname -m)." >&2; exit 1 ;;
  esac

  work=$(mktemp -d)
  trap 'rm -rf "${work:?}"' EXIT
  curl -fsSL "$from/SHA256SUMS" -o "$work/SHA256SUMS"

  program="imara-$name.tar.gz"
  get "$program"
  tar -xzf "$work/$program" -C "$work"
  if [ -e "$home/bin" ]; then
    # Up to 0.1.3 the program was imara.dll.
    [ -f "$home/bin/imara-check.dll" ] || [ -f "$home/bin/imara.dll" ] || { echo "$home/bin holds something other than Imara, so it was left alone." >&2; exit 1; }
    rm -rf "${home:?}/bin"
  fi
  mkdir -p "$home"
  mv "$work/imara-$name" "$home/bin"
  echo "Installed the program: $home/bin/imara"

  code=$(command -v code || true)
  mac="/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code"
  if [ -z "$code" ] && [ -x "$mac" ]; then code=$mac; fi
  if [ -n "$code" ]; then
    get "imara-vscode-$name.vsix"
    "$code" --install-extension "$work/imara-vscode-$name.vsix" --force
    echo 'Installed the VS Code extension. In VS Code, open a project, open the Command Palette and choose "Imara: Open Live View".'
  else
    echo 'The "code" command was not found, so the VS Code extension was not installed.'
  fi

  command -v git >/dev/null || echo "Imara needs git: https://git-scm.com" >&2
  if ! { command -v dotnet >/dev/null && dotnet --list-runtimes | grep -q '^Microsoft\.NETCore\.App [1-9][0-9]\.'; }; then
    echo "Finding repeated code works now. To find C# methods that can hang, also install the .NET SDK, 10 or newer: https://dotnet.microsoft.com/download"
  fi
}

get() {
  echo "Downloading $1"
  curl -fsSL "$from/$1" -o "$work/$1"
  expected=$(awk -v f="$1" '$2 == f { print $1 }' "$work/SHA256SUMS")
  if command -v sha256sum >/dev/null; then actual=$(sha256sum "$work/$1"); else actual=$(shasum -a 256 "$work/$1"); fi
  [ -n "$expected" ] && [ "$expected" = "${actual%% *}" ] || { echo "$1 is not the file that was released. Nothing was installed from it." >&2; exit 1; }
}

# Last, so that a download cut off halfway runs nothing.
main
