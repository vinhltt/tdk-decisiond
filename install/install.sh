#!/bin/sh
# Installs tdkd and tdkd-broker on Linux and macOS.
#
#   curl -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | sh
#
# Options go after "sh -s --":
#
#   --version X   install version X instead of the newest release
#   --system      install into /usr/local/bin for the broker service, or into /opt/tdkd/bin on macOS; must run as root, so pipe
#                 into "sudo sh -s -- --system"
#
# Nothing is installed before the signature of the checksum list, the checksums and the version of both programs were
# checked. The list names no version, so an old release could be served again under a new number; the programs themselves
# show which version they are.
#
# TDKD_INSTALL_BASE_URL names a mirror of the releases page. It answers "latest" with a redirect to "tag/v<version>" and has
# the files under "download/v<version>/". A mirror can only offer what was signed with the key below.
#
# The last line starts the script, so a download that breaks off runs nothing.

set -eu

# No option and no variable changes this key.
public_key='-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8Hg/Has4mifYizK6DsqKDUBuFBWy
6MHk8ZOi2EBToj5PdCussI7jOqcq4cjgR7NuTFEVvYrtNQmnLa6t32syaQ==
-----END PUBLIC KEY-----'

releases_page='https://github.com/vinhltt/tdk-decisiond/releases'

fail() {
  echo "tdkd: $*" >&2
  exit 1
}

usage() {
  echo "usage: install.sh [--version X] [--system]" >&2
  exit 2
}

# Set while the script runs.
download_folder=''
staging_folder=''
replaces_broker=no

clean_up() {
  if [ -n "$staging_folder" ]; then rm -rf "$staging_folder"; fi
  if [ -n "$download_folder" ]; then rm -rf "$download_folder"; fi
}

check_tools() {
  missing=''
  for tool in curl openssl; do
    command -v "$tool" >/dev/null 2>&1 || missing="$missing $tool"
  done
  [ -z "$missing" ] ||
    fail "this script needs:$missing. Without openssl the signature cannot be checked. Install the missing tools and try again."
}

# Prints the platform part of the release files.
find_platform() {
  system="$(uname -s)"
  machine="$(uname -m)"
  case "$system" in
    Linux) system_name='linux' ;;
    Darwin) system_name='osx' ;;
    MINGW* | MSYS* | CYGWIN*) fail "on Windows, use install.ps1 in PowerShell" ;;
    *) fail "there is no release for $system" ;;
  esac
  case "$machine" in
    x86_64 | amd64) echo "$system_name-x64" ;;
    aarch64 | arm64) echo "$system_name-arm64" ;;
    *) fail "there is no release for $system on $machine" ;;
  esac
}

# A version is part of an address and of messages, so only three numbers and the suffix of a test build are accepted.
check_version() {
  case "$1" in
    '' | *[!0-9A-Za-z.-]*) return 1 ;;
  esac
  printf '%s\n' "$1" | grep -Eqx '[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+)?'
}

fetch() {
  curl -fsS --proto "$protocols" --proto-redir "$protocols" --connect-timeout 20 --retry 2 "$@"
}

# The newest release is found from the redirect of its page, so the programs can be compared with that number afterwards.
find_latest() {
  page="$(fetch -o /dev/null -w '%{redirect_url}' "$base_url/latest")" || fail "could not ask $base_url for the newest release"
  latest="${page##*/tag/v}"
  if [ "$latest" = "$page" ] || ! check_version "$latest"; then
    fail "$base_url names no newest release"
  fi
  echo "$latest"
}

# download <file> <largest size in bytes>
download() {
  fetch -L --max-filesize "$2" -o "$download_folder/$1" "$base_url/download/v$version/$1" ||
    fail "could not download $1 of version $version"
}

check_signature() {
  printf '%s\n' "$public_key" >"$download_folder/release-key.pem"
  openssl dgst -sha256 -verify "$download_folder/release-key.pem" -signature "$download_folder/SHA256SUMS.sig" \
    "$download_folder/SHA256SUMS" >/dev/null 2>&1 ||
    fail "the signature of SHA256SUMS is not valid, so this is not a release of tdkd. Nothing was installed."
}

# check_checksum <file>
check_checksum() {
  expected="$(sed -n "s/^\([0-9a-f]\{64\}\)  $1\$/\1/p" "$download_folder/SHA256SUMS")"
  actual="$(openssl dgst -sha256 -r "$download_folder/$1")" || fail "the checksum of $1 could not be computed"
  if [ -z "$expected" ] || [ "$expected" != "${actual%% *}" ]; then
    fail "the checksum of $1 is not the one in SHA256SUMS. Nothing was installed."
  fi
}

# check_program <file>
check_program() {
  printed="$("$1" --version)" || fail "${1##*/} does not run on this machine. Nothing was installed."
  [ "$printed" = "$version" ] ||
    fail "${1##*/} is version $printed and not $version, so an old release was served under a new number. Nothing was installed."
}

# The service account trusts what is in this folder, so nobody but root may change it.
check_system_folder() {
  [ -z "$(find -H "$1" -prune ! -user 0)" ] ||
    fail "$1 does not belong to root, so its owner could replace the broker. Nothing was installed."
  [ -z "$(find -H "$1" -prune \( -perm -0002 -o -perm -0020 ! -group 0 \))" ] ||
    fail "$1 can be changed by users other than root, who could replace the broker. Nothing was installed."
}

# Creates the folder for macOS, whose parts may all be new. An access list there can let others in whatever the mode says. The
# entries that deny something do no harm.
prepare_mac_system_folder() {
  for folder in / /opt /opt/tdkd "$install_folder"; do
    [ -d "$folder" ] || mkdir -m 755 "$folder" || fail "could not create $folder"
    check_system_folder "$folder"
    entries="$(/bin/ls -lde "$folder")" || fail "could not examine $folder"
    case "$entries" in
      *' allow '*) fail "$folder has an access list that may let other users change it. Nothing was installed." ;;
    esac
  done
}

# Every new terminal window on macOS looks for programs in the folders that these files name.
add_to_mac_path() {
  if ! { echo "$install_folder" >/etc/paths.d/tdkd && chmod 644 /etc/paths.d/tdkd; }; then
    echo "tdkd: /etc/paths.d/tdkd could not be written, so call the programs with their folder: $install_folder" >&2
  fi
}

# The programs are started and renamed from inside the install folder: renaming is one step only within a file system, and
# the folder for temporary files may not allow programs to run.
install_programs() {
  if [ "$mac_system_install" = yes ]; then
    prepare_mac_system_folder
  else
    mkdir -p "$install_folder" || fail "could not create $install_folder"
    if [ "$system_install" = yes ]; then check_system_folder "$install_folder"; fi
  fi
  staging_folder="$(mktemp -d "$install_folder/.tdkd-install.XXXXXX")" || fail "you may not write to $install_folder"
  for program in tdkd tdkd-broker; do
    [ ! -d "$install_folder/$program" ] || fail "$install_folder/$program is a folder"
    cp "$download_folder/$program-$platform" "$staging_folder/$program" || fail "could not write to $install_folder"
    chmod 755 "$staging_folder/$program"
  done
  for program in tdkd tdkd-broker; do
    check_program "$staging_folder/$program"
  done

  # A copy to go back to when the second program cannot be put in place.
  if [ -f "$install_folder/tdkd" ]; then
    cp -p "$install_folder/tdkd" "$staging_folder/tdkd.old" || fail "could not write to $install_folder"
  fi
  if [ -f "$install_folder/tdkd-broker" ]; then replaces_broker=yes; fi
  trap '' HUP INT TERM
  mv -f "$staging_folder/tdkd" "$install_folder/tdkd" ||
    fail "$install_folder/tdkd could not be replaced. Nothing was installed."
  if ! mv -f "$staging_folder/tdkd-broker" "$install_folder/tdkd-broker"; then
    restore_client || fail "only $install_folder/tdkd was replaced. Run this script again."
    fail "$install_folder/tdkd-broker could not be replaced. Nothing was installed."
  fi
}

restore_client() {
  if [ -f "$staging_folder/tdkd.old" ]; then
    mv -f "$staging_folder/tdkd.old" "$install_folder/tdkd"
  else
    rm -f "$install_folder/tdkd"
  fi
}

print_next_steps() {
  echo "Installed tdkd and tdkd-broker $version in $install_folder."
  if [ "$mac_system_install" = yes ]; then
    echo "A new terminal window finds them there."
    echo "Next, unless the broker service is installed already, run this yourself in a terminal: sudo $install_folder/tdkd-broker service install"
    return
  fi
  case ":${PATH:-}:" in
    *":$install_folder:"*) ;;
    *) echo "Add $install_folder to your PATH, for example in ~/.profile: export PATH=\"$install_folder:\$PATH\"" ;;
  esac
  echo "Next, unless you have a vault already, run this yourself in a terminal: tdkd-broker setup"
  if [ "$replaces_broker" = yes ]; then
    echo "A broker that is unlocked still runs the old version until you run: tdkd-broker unlock"
  fi
}

main() {
  version=''
  system_install=no
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --version)
        [ "$#" -ge 2 ] || usage
        version="$2"
        check_version "$version" || fail "the version must look like 1.0.0"
        shift
        ;;
      --system) system_install=yes ;;
      *) usage ;;
    esac
    shift
  done

  if [ "$system_install" = yes ]; then
    install_folder='/usr/local/bin'
    if [ "$(uname -s)" = Darwin ]; then install_folder='/opt/tdkd/bin'; fi
    [ "$(id -u)" -eq 0 ] || fail "--system installs into $install_folder and must run as root; pipe the script into: sudo sh -s -- --system"
  else
    [ -n "${HOME:-}" ] || fail "HOME is not set, so there is no folder to install into"
    install_folder="$HOME/.local/bin"
  fi

  check_tools
  platform="$(find_platform)" || exit 1
  mac_system_install=no
  case "$system_install $platform" in "yes osx-"*) mac_system_install=yes ;; esac

  protocols='=https'
  base_url="$releases_page"
  if [ -n "${TDKD_INSTALL_BASE_URL:-}" ]; then
    base_url="${TDKD_INSTALL_BASE_URL%/}"
    protocols='=http,https'
  fi

  if [ -z "$version" ]; then
    version="$(find_latest)" || exit 1
  fi
  echo "Installing tdkd $version for $platform"

  trap clean_up EXIT
  trap 'exit 1' HUP INT TERM
  umask 022
  download_folder="$(mktemp -d)" || fail "could not create a temporary folder"
  download SHA256SUMS 65536
  download SHA256SUMS.sig 1024
  check_signature
  for program in tdkd tdkd-broker; do
    download "$program-$platform" 134217728
    check_checksum "$program-$platform"
  done
  install_programs
  if [ "$mac_system_install" = yes ]; then add_to_mac_path; fi
  print_next_steps
}

{ main "$@"; }
