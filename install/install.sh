#!/bin/sh
# Installs tdkd and tdkd-broker on Linux and macOS.
#
#   curl -fsSL https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.sh | sh
#
# Options go after "sh -s --":
#
#   --version X   install version X instead of the newest release
#   --system      install into /usr/local/bin for the broker service, or into /opt/tdkd/bin on macOS; must run as root, so pipe
#                 into "/usr/bin/sudo /bin/sh -s -- --system". Only the system folders are searched for tools then.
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

releases_page='https://github.com/vinhltt/tdk-decisions/releases'

newline='
'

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
  for tool in curl openssl uname id grep sed awk find ls dirname readlink mktemp mkdir cp mv rm chmod; do
    command -v "$tool" >/dev/null 2>&1 || missing="$missing $tool"
  done
  [ -z "$missing" ] ||
    fail "this script needs:$missing. Without openssl the signature cannot be checked, and without the others the folders cannot be judged. Install the missing tools and try again."
}

# Prints the platform part of the release files.
find_platform() {
  system="$kernel"
  machine="$(uname -m)" || fail "could not ask which machine this is"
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

# -q first: curl then reads no .curlrc, and sudo may leave the HOME of the user in place.
fetch() {
  curl -q -fsS --proto "$protocols" --proto-redir "$protocols" --connect-timeout 20 --retry 2 "$@"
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

# found <path> <find test...>
# Succeeds when the path itself passes the test. When find cannot answer, the script stops: an empty answer would read as
# "nobody else may write here".
found() {
  where="$1"
  shift
  yes="$(find "$where" -prune "$@")" || fail "could not examine $where, so it cannot be judged. Nothing was installed."
  no="$(find "$where" -prune ! \( "$@" \))" || fail "could not examine $where, so it cannot be judged. Nothing was installed."
  # Exactly one of the two must name the path: a find that prints nothing, or too much, has not answered.
  if [ "$yes" = "$where" ] && [ -z "$no" ]; then return 0; fi
  if [ -z "$yes" ] && [ "$no" = "$where" ]; then return 1; fi
  fail "could not examine $where, so it cannot be judged. Nothing was installed."
}

# fix_with <folder> <command>
# Prints how to take the access away. Whoever does not own the folder cannot run chmod or setfacl on it.
fix_with() {
  if found "$1" ! -user "$run_user"; then
    echo "Ask the owner of the folder, or root, to run: $2"
  else
    echo "Run: $2"
  fi
}

# The group of this user when nobody else belongs to it. Many systems give every user such a group and let it write to new
# folders, which is no access for others. A function that stops the script with fail must not be used where only a
# subshell would end: callers of this one write "|| exit 1".
private_group() {
  # The members of a group are kept in the directory service of macOS and not in these files, so no group counts as private.
  [ "$kernel" = Darwin ] && return 0
  [ -r /etc/passwd ] && [ -r /etc/group ] || return 0
  my_uid="$(id -u)" || fail "could not ask who you are. Nothing was installed."
  # The primary group of this account in /etc/passwd, where the first line for a number counts, as in the C library. id -g would
  # name the group that newgrp or sg gave this shell instead.
  my_gid="$(awk -F: -v me="$my_uid" '$3 == me { print $4; exit }' /etc/passwd)" ||
    fail "could not read /etc/passwd, so the groups cannot be judged. Nothing was installed."
  [ -n "$my_gid" ] || return 0
  # Only a group that this account is the primary group of in /etc/passwd can be private, and nobody else may be in it by
  # /etc/passwd or /etc/group. The group of root is no exception: it is private to root when root is alone in it. An account
  # that is not listed there (LDAP, SSSD) may have a group like "users", whose members the files do not show.
  awk -F: -v gid="$my_gid" -v me="$my_uid" '
    FILENAME == "/etc/passwd" { if ($4 == gid) { names[$1] = 1; if ($3 != me) shared = 1; else mine = 1 } next }
    $3 == gid { found = 1; n = split($4, members, ","); for (i = 1; i <= n; i++) if (members[i] != "" && !(members[i] in names)) shared = 1 }
    END { if (found && mine && !shared) print gid }' /etc/passwd /etc/group ||
    fail "could not read /etc/passwd and /etc/group, so the groups cannot be judged. Nothing was installed."
}

# Succeeds when ls is the one of busybox, which cannot show that a list exists.
ls_is_busybox() {
  case "$(ls --help 2>&1 || true)" in
    *[Bb]usy[Bb]ox*) return 0 ;;
  esac
  return 1
}

# Prints "unsafe" when an access control list of macOS lets an account other than this one change the folder. An entry that denies
# something does no harm.
mac_acl_verdict() {
  # The one of the system: another ls in the PATH may not know these lists.
  entries="$(/bin/ls -led "$1")" || fail "could not examine $1. Nothing was installed."
  me_name="$(id -un)" || fail "could not ask who you are. Nothing was installed."
  printf '%s\n' "$entries" | awk -v me="$me_name" '
    BEGIN {
      n = split("read list list_directory execute search readattr readextattr readsecurity synchronize file_inherit directory_inherit limit_inherit only_inherit", names, " ")
      for (j = 1; j <= n; j++) harmless[names[j]] = 1
    }
    /^ *[0-9]+: / {
      for (i = 2; i < NF; i++) if ($i ~ /^allow(,|$)/) {
        # Only these rights, and the flags of inheritance, do no harm; any other right, also one that is not known, counts.
        n = split($(i + 1), rights, ",")
        for (j = 1; j <= n; j++)
          if (!(rights[j] in harmless) && $2 != "user:" me && $2 != "user:root") print "unsafe"
      }
    }' || fail "could not read the access control list of $1. Nothing was installed."
}

# Prints "unsafe" when an access control list lets an account other than this one write to the folder, "group" when only the
# group part of the plain mode does, and "unreadable" when getfacl printed nothing. getfacl lists the entries; with a list the
# group part of the mode is only the mask, so the entries decide.
acl_verdict() {
  command -v getfacl >/dev/null 2>&1 ||
    fail "$1 has an access control list that this script cannot read without getfacl. Install it (package acl), or remove the list with: setfacl -b $1. Nothing was installed."
  entries="$(getfacl -cn -- "$1" 2>/dev/null)" ||
    fail "could not read the access control list of $1, so it cannot be judged. Nothing was installed."
  printf '%s\n' "$entries" | awk -F: -v me="$safe_user" -v private="$private" -v group="$2" '
    function writes(entry) { return substr(entry, 2, 1) == "w" }
    /^default:/ { next }
    $1 == "mask" { mask = substr($3, 1, 3); next }
    { kind[++n] = $1; id[n] = $2; perm[n] = substr($3, 1, 3)
      if ($1 == "user" && $2 == "") haveUser = 1
      if ($1 == "group" && $2 == "") haveGroup = 1
      if ($1 == "other") haveOther = 1 }
    END {
      # A list without its three basic entries is not a list that was read.
      if (!haveUser || !haveGroup || !haveOther) print "unreadable"
      allowed = (mask == "" || writes(mask))
      for (i = 1; i <= n; i++) {
        if (!allowed || !writes(perm[i])) continue
        if (kind[i] == "user" && id[i] != "" && id[i] != 0 && id[i] != me) print "unsafe"
        if (kind[i] == "group" && id[i] != "" && id[i] != private) print "unsafe"
        if (kind[i] == "group" && id[i] == "" && group != private) print (mask == "" ? "group" : "unsafe")
      }
    }' || fail "could not read the access control list of $1, so it cannot be judged. Nothing was installed."
}

# mode_problem <folder>
mode_problem() {
  echo "$1 can be changed by users other than $trusted_writer, who could replace the programs. Nothing was installed. $(fix_with "$1" "chmod go-w $1")"
}

# check_folder <folder> <yes when it is above the install folder>
# Stops when another account could change the folder: that account could put other programs in the place of the ones
# installed. A folder above that every user may write to and that has the sticky bit, such as /tmp, is no harm, because only
# the owner of an entry can rename it. A folder that cannot be examined is refused, like one that is not safe.
check_folder() {
  # found asks about the path itself and follows no link, so a link must never get here: check_path walks through each one.
  [ ! -L "$1" ] || fail "$1 is a link, which is not judged like a folder. Nothing was installed."
  if found "$1" ! -user 0 ! -user "$safe_user"; then
    fail "$1 does not belong to $trusted_owner, so its owner could replace the programs. Nothing was installed."
  fi
  acl_problem="$1 has an access control list that lets users other than $trusted_writer change it, and they could replace the programs. Nothing was installed."
  if [ "$2" = yes ] && found "$1" -perm -1000; then
    # On macOS an entry that allows deleting in the folder wins over the sticky bit.
    if [ "$kernel" = Darwin ]; then
      verdict="$(mac_acl_verdict "$1")" || exit 1
      [ -z "$verdict" ] || fail "$acl_problem $(fix_with "$1" "chmod -N $1")"
    fi
    return 0
  fi
  if found "$1" -perm -0002; then fail "$(mode_problem "$1")"; fi
  # shellcheck disable=SC2012 # only ls prints the ACL marker, the owner and the group in one place
  listing="$(ls -ldn "$1")" || fail "could not examine $1, so it cannot be judged. Nothing was installed."
  group="$(printf '%s\n' "$listing" | awk '{ print $4 }')" || fail "could not read the group of $1. Nothing was installed."
  case "$group" in
    '' | *[!0-9]*) fail "could not read the group of $1. Nothing was installed." ;;
  esac
  mark="$(printf '%s\n' "$listing" | awk '{ print ($1 ~ /[+]$/) ? "list" : "plain" }')" || fail "could not examine $1. Nothing was installed."
  if [ "$kernel" = Darwin ]; then
    # It counts on top of the mode there. "ls -l" shows no plus sign when the folder has extended attributes as well.
    verdict="$(mac_acl_verdict "$1")" || exit 1
    [ -z "$verdict" ] || fail "$acl_problem $(fix_with "$1" "chmod -N $1")"
  elif command -v getfacl >/dev/null 2>&1 || [ "$mark" = list ]; then
    # getfacl is asked whenever it exists, because the ls of busybox shows no plus sign for a list.
    verdict="$(acl_verdict "$1" "$group")" || exit 1
    case "$verdict" in
      '') return 0 ;;
      *unsafe* | *unreadable*) fail "$acl_problem $(fix_with "$1" "setfacl -b $1")" ;;
      *) fail "$(mode_problem "$1")" ;;
    esac
  fi
  # No group is trusted because of its number, not even that of root: only a group of this user alone.
  if found "$1" -perm -0020 && [ "$group" != "$private" ]; then fail "$(mode_problem "$1")"; fi
  # With a list, the group part of the mode is only a mask, and this ls and no getfacl cannot show whether there is one.
  if found "$1" -perm -0020 && ls_is_busybox; then
    fail "$1 can be changed by its group, and this system cannot show whether an access control list lets others change it too. Nothing was installed. $(fix_with "$1" "chmod g-w $1")"
  fi
}

# check_link <link>
# Whoever owns a link can make it lead somewhere else after this script has looked. The folder that holds it was judged
# before its name was looked up.
check_link() {
  if found "$1" ! -user 0 ! -user "$safe_user"; then
    fail "$1 is a link that does not belong to $trusted_owner, so its owner could point it elsewhere. Nothing was installed."
  fi
}

# check_path <path to an existing file or folder>
# Walks the path from / the way the system does, and judges what it steps through: each link, the folder that holds it, and
# then the real folder at the end and every folder above that.
check_path() {
  case "$1" in
    *"$newline"*) fail "the path $1 has a line break in it, which this script does not judge. Nothing was installed." ;;
  esac
  rest="$1"
  case "$rest" in
    /*) ;;
    *) rest="$PWD/$rest" ;;
  esac
  at=/
  hops=0
  while [ -n "$rest" ]; do
    part="${rest%%/*}"
    case "$rest" in
      */*) rest="${rest#*/}" ;;
      *) rest='' ;;
    esac
    case "$part" in
      '' | .) continue ;;
    esac
    # A name is looked up in this folder, `..` too, so whoever may write here could put something else in its place.
    check_folder "$at" yes
    if [ "$part" = .. ]; then
      at="$(dirname "$at")" || fail "could not find the folder above $at. Nothing was installed."
      continue
    fi
    step="${at%/}/$part"
    if [ -L "$step" ]; then
      hops=$((hops + 1))
      [ "$hops" -le 40 ] || fail "$1 leads through too many links. Nothing was installed."
      check_link "$step"
      target="$(readlink "$step")" || fail "could not read the link $step"
      case "$target" in
        *"$newline"*) fail "the link $step leads to a name with a line break in it, which this script does not judge. Nothing was installed." ;;
      esac
      case "$target" in
        /*)
          at=/
          rest="${target#/}/$rest"
          ;;
        *) rest="$target/$rest" ;;
      esac
    else
      at="$step"
    fi
  done
  [ -e "$at" ] || fail "$at does not exist"
  # The folders above were judged when the walk looked a name up in each of them.
  check_folder "$at" no
}

# check_file <file in the install folder>
# Judged like a folder, because whoever may change the file can change what the root account runs.
check_file() {
  if [ -L "$1" ]; then check_path "$1"; else check_folder "$1" no; fi
}

# The programs that the system or the user starts later are in this folder, so nobody else may change it, nor any folder above
# it, nor a link on the way, nor the folder that holds a link. Nothing in the folder is started, and nothing is downloaded,
# before this has passed. What is downloaded stays in a staging folder inside it, which only the trusted accounts can reach.
prepare_install_folder() {
  if [ "$system_install" = yes ]; then
    safe_user=0
    trusted_owner=root
    trusted_writer=root
  else
    safe_user="$(id -u)" || fail "could not ask who you are. Nothing was installed."
    trusted_owner='you or root'
    trusted_writer=you
  fi
  run_user="$(id -u)" || fail "could not ask who you are. Nothing was installed."
  private="$(private_group)" || exit 1
  case "$install_folder" in
    *"$newline"*) fail "the name of the install folder has a line break in it, which this script does not judge. Nothing was installed." ;;
  esac

  # The folders that exist are judged before one is made in them.
  existing="$install_folder"
  while [ ! -e "$existing" ] && [ ! -L "$existing" ]; do existing="$(dirname "$existing")" || fail "could not find the folder above $existing"; done
  check_path "$existing"
  mkdir -p "$install_folder" || fail "could not create $install_folder"
  check_path "$install_folder"
  remove_old_staging
  staging_folder="$(mktemp -d "$install_folder/.tdkd-install.XXXXXX")" || fail "you may not write to $install_folder"
  download_folder="$staging_folder"
}

# Prints "after" when version $1 comes after version $2, and "not-after" otherwise. A suffix, as in 0.0.0-dev, comes before the
# release with the same numbers.
version_order() {
  awk -v a="$1" -v b="$2" 'BEGIN {
    split(a, x, "-"); split(b, y, "-")
    split(x[1], p, "."); split(y[1], q, ".")
    for (i = 1; i <= 3; i++) if (p[i] + 0 != q[i] + 0) { print (p[i] + 0 > q[i] + 0) ? "after" : "not-after"; exit }
    if (x[2] == y[2]) print "not-after"
    else if (x[2] == "") print "after"
    else if (y[2] == "") print "not-after"
    else print (x[2] > y[2]) ? "after" : "not-after"
  }' || fail "could not compare the versions. Nothing was installed."
}

# Succeeds when check_file accepts a file, and says nothing either way.
program_is_safe() {
  ( check_file "$1" ) >/dev/null 2>&1
}

# Prints the version of an installed program, or nothing when it is missing or does not print a version.
installed_version() {
  [ -x "$install_folder/$1" ] || return 0
  # A program that someone else may change is not started: this runs as root with --system. It is replaced below all the
  # same, and that is the way back after the folder was open to others, so it does not stop the installation.
  if ! program_is_safe "$install_folder/$1"; then
    echo "tdkd: $install_folder/$1 is not started and is replaced, because another account could have changed it, or it could not be examined." >&2
    return 0
  fi
  shown="$("$install_folder/$1" --version 2>/dev/null)" || return 0
  if check_version "$shown"; then echo "$shown"; fi
}

# Without --version the newest release is installed, and it can be older than what is installed when the page of the releases
# answers with an old one. Going back is done only when it is asked for.
check_not_older() {
  for program in tdkd tdkd-broker; do
    installed="$(installed_version "$program")" || exit 1
    [ -n "$installed" ] || continue
    order="$(version_order "$installed" "$version")" || exit 1
    case "$order" in
      after | not-after) ;;
      *) fail "could not compare the versions. Nothing was installed." ;;
    esac
    if [ "$order" = after ]; then
      if [ "$version_asked" = yes ]; then
        echo "Going back from $installed to $version."
        return 0
      fi
      fail "version $installed is installed, and the newest release is $version, which is older. Nothing was installed. To go back to it anyway, run this script again with --version $version."
    fi
  done
}

# Staging folders of runs that were cut off stay behind; one that is an hour old belongs to no run that is still going.
remove_old_staging() {
  find "$install_folder" -maxdepth 1 -type d -name '.tdkd-install.*' -mmin +60 -exec rm -rf {} + 2>/dev/null || true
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
  for program in tdkd tdkd-broker; do
    [ ! -d "$install_folder/$program" ] || fail "$install_folder/$program is a folder"
    cp "$download_folder/$program-$platform" "$staging_folder/$program" || fail "could not write to $install_folder"
    chmod 755 "$staging_folder/$program"
  done
  for program in tdkd tdkd-broker; do
    check_program "$staging_folder/$program"
  done

  # A copy to go back to when the second program cannot be put in place.
  # Only a client that was judged is kept for that: the copy would come back as it was, whoever made it.
  client_is_lost=no
  if [ -f "$install_folder/tdkd" ]; then
    if program_is_safe "$install_folder/tdkd"; then
      cp -p "$install_folder/tdkd" "$staging_folder/tdkd.old" || fail "could not write to $install_folder"
    else
      client_is_lost=yes
    fi
  fi
  if [ -f "$install_folder/tdkd-broker" ]; then replaces_broker=yes; fi
  trap '' HUP INT TERM
  mv -f "$staging_folder/tdkd" "$install_folder/tdkd" ||
    fail "$install_folder/tdkd could not be replaced. Nothing was installed."
  if ! mv -f "$staging_folder/tdkd-broker" "$install_folder/tdkd-broker"; then
    restore_client || fail "only $install_folder/tdkd was replaced. Run this script again."
    [ "$client_is_lost" = no ] ||
      fail "$install_folder/tdkd-broker could not be replaced. $install_folder/tdkd was removed, because another account could have changed it. Run this script again."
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
  if [ "$system_install" = yes ]; then
    if [ "$mac_system_install" = yes ]; then
      echo "A new terminal window finds them there."
      restart='sudo /bin/launchctl kickstart -k system/tdkd-broker'
    else
      restart='sudo systemctl restart tdkd-broker'
    fi
    echo "Next, unless the broker service is installed already, run this yourself in a terminal: sudo $install_folder/tdkd-broker service install"
    echo "A service that is installed already still runs the old version until you restart it: $restart"
    return
  fi
  profile=.profile
  if [ "$kernel" = Darwin ]; then profile=.zprofile; fi
  case ":${PATH:-}:" in
    *":$install_folder:"*) ;;
    *) echo "Add $install_folder to your PATH, for example in ~/$profile: export PATH=\"$install_folder:\$PATH\"" ;;
  esac
  echo "Next, unless you have a vault already, run this yourself in a terminal: tdkd-broker setup"
  if [ "$replaces_broker" = yes ]; then
    echo "A broker that is unlocked still runs the old version until you run: tdkd-broker unlock"
  fi
}

main() {
  # Before anything is looked up in the PATH. A system install runs as root, and the PATH of a user may hold a folder that
  # the user writes to. Only builtins run here.
  for argument in "$@"; do
    if [ "$argument" = --system ]; then
      PATH=/usr/bin:/bin:/usr/sbin:/sbin
      export PATH
      break
    fi
  done

  check_tools
  kernel="$(uname -s)" || fail "could not ask which system this is"

  version=''
  version_asked=no
  system_install=no
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --version)
        [ "$#" -ge 2 ] || usage
        version="$2"
        version_asked=yes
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
    if [ "$kernel" = Darwin ]; then install_folder='/opt/tdkd/bin'; fi
    [ "$(id -u)" -eq 0 ] || fail "--system installs into $install_folder and must run as root; pipe the script into: /usr/bin/sudo /bin/sh -s -- --system"
  else
    [ -n "${HOME:-}" ] || fail "HOME is not set, so there is no folder to install into"
    install_folder="$HOME/.local/bin"
  fi

  platform="$(find_platform)" || exit 1
  mac_system_install=no
  case "$system_install $platform" in "yes osx-"*) mac_system_install=yes ;; esac

  protocols='=https'
  base_url="$releases_page"
  if [ -n "${TDKD_INSTALL_BASE_URL:-}" ]; then
    base_url="${TDKD_INSTALL_BASE_URL%/}"
    protocols='=http,https'
  fi

  trap clean_up EXIT
  trap 'exit 1' HUP INT TERM
  umask 022
  prepare_install_folder
  if [ -z "$version" ]; then
    version="$(find_latest)" || exit 1
  fi
  echo "Installing tdkd $version for $platform"
  check_not_older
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
