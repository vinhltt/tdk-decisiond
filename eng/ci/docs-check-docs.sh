#!/usr/bin/env bash
# Compares the user documentation (README.md and docs/) with the published programs and with the repository: every command
# and flag, the install options, the exit code table, the links and their anchors. It also refuses text that looks like a
# real key. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published programs.
#
# The programs are only asked for --help. They print the help of the parent for an unknown command, and any help at all for
# an unknown flag, both with exit code 0, so the documented words are compared with the text of the help instead.
set -Eeuo pipefail

bin_dir="$(cd "${TDKD_BIN_DIR:?TDKD_BIN_DIR must name the folder with the published programs}" && pwd)"
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
trap 'echo "docs-check-docs.sh: stopped by the failure of line $LINENO" >&2' ERR
export HOME="$work/home" XDG_CONFIG_HOME="$work/home/.config" XDG_RUNTIME_DIR="$work/run"
mkdir -p "$HOME" "$XDG_RUNTIME_DIR"

problems=0
problem() {
  echo "docs-check-docs.sh: $*" >&2
  problems=$((problems + 1))
}

pages=(README.md docs/*.md)
[ -f "${pages[1]}" ] || { echo "docs-check-docs.sh: there is no page in docs/" >&2; exit 1; }

# ---- What the programs offer -----------------------------------------------------------------------------------------

declare -A children=() # command path -> its subcommands, with a space around each
declare -A flags=()    # command path -> its long options, one per line as the help shows them: --source <env|exec> (REQUIRED)
declare -A operands=() # command path -> its arguments as the usage line shows them: <name> [<model>...]
declare -A documented=()
all_flags=" "

# read_help <program> [subcommand]... - asks for the help of this command and of everything below it.
read_help() {
  local path="$*" help usage child
  help="$("$bin_dir/$1" "${@:2}" --help)"
  usage="$(sed -n '/^Usage:/{n;s/^ *//;p;q;}' <<<"$help")"
  case "$usage" in
    "$path" | "$path "*) ;;
    *) echo "docs-check-docs.sh: '$path --help' describes '$usage'" >&2; exit 1 ;;
  esac

  usage="${usage#"$path"}"
  usage="${usage//\[options\]/}"
  operands[$path]="${usage//\[command\]/}"
  flags[$path]="$(sed -n '/^Options:/,/^$/{s/^  \(-?, -h, \)\{0,1\}\(--.*\)$/\2/p;}' <<<"$help" | sed 's/   *.*//')"
  all_flags+="$(sed 's/ .*//' <<<"${flags[$path]}" | tr '\n' ' ')"
  children[$path]=" "
  for child in $(sed -n '/^Commands:/,/^$/s/^  \([a-z][a-z-]*\).*/\1/p' <<<"$help"); do
    children[$path]+="$child "
    read_help "$@" "$child"
  done
}

for program in tdkd tdkd-broker; do
  [ -x "$bin_dir/$program" ] || { echo "docs-check-docs.sh: $bin_dir/$program is not an executable program" >&2; exit 1; }
  read_help "$program"
done

# ---- What the pages say ----------------------------------------------------------------------------------------------

# Prints one record per thing to check: kind, page, line and text, separated by tabs.
#   shell   a command line of a sh or powershell block, with its continuation lines joined
#   span    inline code
#   link    the target of a link
#   anchor  the anchor GitHub gives a heading
#   broken  something this script could not read, which would go unchecked
read_page() {
  awk -v page="$1" '
    function emit(kind, line, text) { printf "%s\t%s\t%d\t%s\n", kind, page, line, text }
    function anchor_of(text) {
      gsub(/\]\([^)]*\)/, "", text)
      text = tolower(text)
      gsub(/[^a-z0-9 _-]/, "", text)
      gsub(/ /, "-", text)
      return text
    }
    /^ *```/ {
      if (language == "") {
        language = $0
        gsub(/[ `]/, "", language)
        opened = FNR
        if (language !~ /^(sh|powershell|json|text)$/) {
          emit("broken", FNR, "a code block is marked \"" language "\" instead of sh, powershell, json or text")
          language = "text"
        }
      } else {
        language = ""
      }
      next
    }
    language == "sh" || language == "powershell" {
      line = $0
      sub(/^ +/, "", line)
      if (command == "") { first = FNR }
      if ((language == "sh" && line ~ /\\$/) || (language == "powershell" && line ~ /`$/)) {
        command = command substr(line, 1, length(line) - 1)
        next
      }
      command = command line
      if (command != "") { emit("shell", first, command) }
      command = ""
      next
    }
    language != "" { next }
    /^#+ / {
      heading = $0
      sub(/^#+ +/, "", heading)
      anchor = anchor_of(heading)
      emit("anchor", FNR, seen[anchor]++ ? anchor "-" seen[anchor] - 1 : anchor)
    }
    {
      rest = $0
      while (match(rest, /`[^`]+`/)) {
        emit("span", FNR, substr(rest, RSTART + 1, RLENGTH - 2))
        rest = substr(rest, 1, RSTART - 1) " " substr(rest, RSTART + RLENGTH)
      }
      if (rest ~ /`/) { emit("broken", FNR, "inline code does not end on its line") }
      while (match(rest, /\]\([^)]+\)/)) {
        emit("link", FNR, substr(rest, RSTART + 2, RLENGTH - 3))
        rest = substr(rest, RSTART + RLENGTH)
      }
    }
    END { if (language != "") { emit("broken", opened, "a code block does not end") } }
  ' "$1"
}

for page in "${pages[@]}"; do
  read_page "$page"
done >"$work/records"

# ---- Commands and flags ----------------------------------------------------------------------------------------------

# The number of arguments in a part of a usage line, such as "<name> [<model>...]".
count_operands() {
  local marks="${1//[^<]/}"
  echo "${#marks}"
}

# check_command <place> <whole: yes|no> <word>... - compares the words from the program name on with the help. A whole
# command also needs everything the program requires; inline code may name just a part.
check_command() {
  local place="$1" whole="$2" path="$3" word flag shown value needed given=0 used=" "
  shift 3
  while [ "$#" -gt 0 ] && [[ "${children[$path]}" == *" $1 "* ]]; do
    path+=" $1"
    shift
  done
  documented[$path]=yes
  if [ "${children[$path]}" != " " ] && [ "$#" -gt 0 ] && [[ "$1" != -* ]]; then
    problem "$place: '$path' has no command '$1'"
    return
  fi
  if [ "${children[$path]}" != " " ] && [ "$#" -eq 0 ] && [ "$whole" = yes ]; then
    problem "$place: '$path' is not a whole command"
    return
  fi

  while [ "$#" -gt 0 ]; do
    word="$1"
    shift
    case "$word" in
      --) break ;; # What follows belongs to another program.
      --*)
        flag="${word%%=*}"
        shown="$(grep -E -e "^$flag( |$)" <<<"${flags[$path]}" || true)"
        if [ -z "$shown" ]; then
          problem "$place: '$path' has no option '$flag'"
          continue
        fi
        used+="$flag "
        [[ "$shown" == *"<"* ]] || continue
        if [[ "$word" == *=* ]]; then
          value="${word#*=}"
        elif [ "$#" -gt 0 ]; then
          value="$1"
          shift
        elif [ "$whole" = yes ]; then
          problem "$place: the option '$flag' of '$path' has no value"
          continue
        else
          continue
        fi
        needed="$(sed -n 's/^--[a-z-]* <\([^>]*|[^>]*\)>.*/\1/p' <<<"$shown")"
        if [ -n "$needed" ] && [[ "$value" != "<"* ]] && [[ "|$needed|" != *"|$value|"* ]]; then
          problem "$place: '$path' takes '$flag <$needed>', not '$value'"
        fi
        ;;
      -*) problem "$place: the option '$word' of '$path' is not written in its long form" ;;
      *) given=$((given + 1)) ;;
    esac
  done

  needed="$(count_operands "${operands[$path]//\[*\]/}")"
  if [ "$whole" = yes ]; then
    [ "$given" -ge "$needed" ] || [ "$used" = " --version " ] \
      || problem "$place: '$path' needs$(tr -s ' ' <<<"${operands[$path]}")"
    while read -r flag _; do
      [ -z "$flag" ] || [[ "$used" == *" $flag "* ]] || problem "$place: '$path' needs the option '$flag'"
    done < <(grep -F '(REQUIRED)' <<<"${flags[$path]}" || true)
  fi
  if [[ "${operands[$path]}" != *...* ]] && [ "$given" -gt "$(count_operands "${operands[$path]}")" ]; then
    problem "$place: '$path' takes fewer arguments than that"
  fi
}

# find_command <place> <whole: yes|no> <text> - checks the first tdkd or tdkd-broker command of each part of a pipeline.
find_command() {
  local place="$1" whole="$2" part word i
  local -a words
  while IFS= read -r part; do
    read -r -a words <<<"$part"
    # These take the name of the service, which is the same.
    [[ "$part" =~ ^((sudo )?(systemctl|journalctl)|(Start|Stop|Restart)-Service) ]] && continue
    for i in "${!words[@]}"; do
      word="${words[$i]}"
      if [ "$word" = tdkd ] || [ "$word" = tdkd-broker ]; then
        if [ "$whole" = yes ] || [ "${#words[@]}" -gt $((i + 1)) ]; then
          check_command "$place" "$whole" "${words[@]:i}"
          checked=$((checked + 1))
        fi
        break
      fi
    done
  done < <(sed -E "s/\& \"C:\\\\Program Files\\\\tdkd\\\\(tdkd(-broker)?)\.exe\"/\1/g; s/'(tdkd[^']*)'/\1/g; s/'[^']*'/QUOTED/g; s/\"[^\"]*\"/QUOTED/g; s/(^| )# .*//; s/ [<>] *[^ ]+//g; s/&&|\|\||[;|]( |$)/\n/g" <<<"$3")
}

# The options of the install scripts, which have no --help.
check_installer() {
  local place="$1" text="$2" option
  if [[ "$text" == *install.sh* ]]; then
    for option in $(grep -oE -e ' --[a-z-]+' <<<"${text#*install.sh}" || true); do
      grep -qE -e "^ +$option\)" install/install.sh || problem "$place: install.sh has no option '$option'"
    done
  elif [[ "$text" == *install.ps1* ]]; then
    for option in $(grep -oE -e ' -[A-Z][A-Za-z]+' <<<"${text#*install.ps1}" || true); do
      grep -qE -e '^param\(.*\$'"${option#-}"'\b' install/install.ps1 || problem "$place: install.ps1 has no option '$option'"
    done
  fi
}

checked=0
# The options of other programs that the pages name on their own.
other_flags=" --system --judge "
while IFS=$'\t' read -r kind page line text; do
  place="$page:$line"
  case "$kind" in
    broken) problem "$place: $text" ;;
    shell)
      find_command "$place" yes "$text"
      check_installer "$place" "$text"
      ;;
    span)
      find_command "$place" no "$text"
      if [[ "$text" == --[a-z]* ]]; then
        flag="${text%%[ =]*}"
        [[ "$all_flags$other_flags" == *" $flag "* ]] || problem "$place: no program has the option '$flag'"
      fi
      ;;
  esac
done <"$work/records"
[ "$checked" -gt 0 ] || problem "no command was found in the pages, so nothing was compared"

for path in "${!children[@]}"; do
  [ "${children[$path]}" != " " ] || [ -n "${documented[$path]:-}" ] || problem "no page shows the command '$path'"
done

# ---- Exit codes ------------------------------------------------------------------------------------------------------

source_codes="src/Tdkd.Contracts/ExitCodes.cs"
declare -A number_of=()
while read -r name number; do
  number_of[$name]="$number"
done < <(sed -nE 's/^ *public const int ([A-Za-z]+) = ([0-9]+);.*/\1 \2/p' "$source_codes")
while IFS='|' read -r name user meaning; do
  case "$user" in
    Client) user="tdkd" ;;
    Broker) user="tdkd-broker" ;;
    Both) user="both" ;;
  esac
  echo "${number_of[$name]}|$name|$user|$meaning"
done < <(tr '\n' ' ' <"$source_codes" \
  | grep -oE 'new\([A-Za-z]+, nameof\([A-Za-z]+\), ExitCodeUser\.[A-Za-z]+, *"[^"]*"\)' \
  | sed -E 's/^new\(([A-Za-z]+), [^,]*, ExitCodeUser\.([A-Za-z]+), *"(.*)"\)$/\1|\2|\3/') >"$work/codes-of-source"
sed -nE 's/^\| *([0-9]+) *\| *([^|]*[^| ]) *\| *([^|]*[^| ]) *\| *([^|]*[^| ]) *\|.*/\1|\2|\3|\4/p' docs/exit-codes.md \
  | tr -d '`' >"$work/codes-of-page"
[ "$(wc -l <"$work/codes-of-source")" -eq "${#number_of[@]}" ] || problem "$source_codes could not be read completely"
if ! diff -u --label "$source_codes" --label docs/exit-codes.md "$work/codes-of-source" "$work/codes-of-page" >&2; then
  problem "docs/exit-codes.md differs from $source_codes"
fi
while IFS=: read -r page line text; do
  grep -q "^${text##* }|" "$work/codes-of-source" || problem "$page:$line: there is no $text"
done < <(grep -noiE 'exit code [0-9]+' /dev/null "${pages[@]}" || true)

# ---- Links -----------------------------------------------------------------------------------------------------------

linked=" "
while IFS=$'\t' read -r kind page line text; do
  [ "$kind" = link ] || continue
  case "$text" in
    https://*) continue ;;
    http://* | *:*) problem "$page:$line: the link '$text' is neither https nor a file of the repository"; continue ;;
  esac
  file="${text%%#*}"
  if [ -z "$file" ]; then
    file="$page"
  else
    file="$(realpath -m --relative-to=. "$(dirname "$page")/$file")"
  fi
  if [[ "$file" == ../* ]] || [ ! -e "$file" ]; then
    problem "$page:$line: the link '$text' leads to no file"
    continue
  fi
  [ "$page" != README.md ] || linked+="$file "
  if [[ "$text" == *"#"* ]]; then
    grep -qxF "${text#*#}" < <(read_page "$file" | awk -F '\t' '$1 == "anchor" { print $4 }') \
      || problem "$page:$line: $file has no heading for the link '$text'"
  fi
done <"$work/records"
for page in docs/*.md; do
  [[ "$linked" == *" $page "* ]] || problem "README.md does not link to $page"
done

# ---- Secrets ---------------------------------------------------------------------------------------------------------

# Only the place is printed, so that a key that did get in does not end up in the log as well.
key_patterns=(
  'age1[0-9a-z]{20,}'
  'AGE-(SECRET-KEY|PLUGIN)-[0-9A-Z-]{20,}'
  'sk-[0-9A-Za-z_-]{12,}'
  'vck_[0-9A-Za-z_-]{12,}'
  'AIza[0-9A-Za-z_-]{20,}'
  'gh[opsur]_[0-9A-Za-z]{20,}'
  'github_pat_[0-9A-Za-z_]{20,}'
  'AKIA[0-9A-Z]{16}'
  'Bearer [0-9A-Za-z._-]{12,}'
  'PRIVATE KEY-----'
  '(^|[^0-9a-f])[0-9a-f]{32}([^0-9a-f]|$)' # A token or an account id.
)
while IFS=: read -r page line _; do
  problem "$page:$line: this looks like a real key or account id; use an obvious placeholder"
done < <(grep -nE "$(IFS='|'; echo "${key_patterns[*]}")" /dev/null "${pages[@]}" || true)

if [ "$problems" -gt 0 ]; then
  echo "docs-check-docs.sh: $problems problem(s)" >&2
  exit 1
fi
echo "The documentation matches the published programs: ${#pages[@]} pages, $checked commands"
