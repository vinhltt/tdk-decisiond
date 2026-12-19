#!/usr/bin/env bash
# Compares the skill with the published programs, which the unit tests cannot reach: that the installed copy of an
# ahead-of-time binary is the repository's skill, and that the broker commands the skill names exist.
# Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published programs.
set -euo pipefail

bin_dir="${TDKD_BIN_DIR:?TDKD_BIN_DIR must name the folder with the published programs}"
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
skill="$repo/skills/tdkd"
tdkd="$(cd "$bin_dir" && pwd)/tdkd"
[ -x "$tdkd" ] || { echo "docs-check-skill.sh: $tdkd is not an executable program" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
export HOME="$work/home" XDG_CONFIG_HOME="$work/home/.config" XDG_RUNTIME_DIR="$work/run"
mkdir -p "$HOME" "$XDG_RUNTIME_DIR"

# Every agent, in the project and for the user, gets a copy that is the repository's skill byte for byte.
for entry in claude:.claude codex:.agents agents:.agents; do
  agent="${entry%%:*}"
  folder="${entry##*:}/skills/tdkd"
  project="$work/project-$agent"
  mkdir -p "$project"
  (cd "$project" && "$tdkd" skill install --agent "$agent" > /dev/null)
  diff -r "$project/$folder" "$skill"
  "$tdkd" skill install --agent "$agent" --global > /dev/null
  diff -r "$HOME/$folder" "$skill"
done

# A second run changes nothing, and a hand-edited file is kept until --force.
project="$work/project-claude"
(cd "$project" && "$tdkd" skill install --agent claude > /dev/null)
echo "edited by hand" > "$project/.claude/skills/tdkd/SKILL.md"
if (cd "$project" && "$tdkd" skill install --agent claude > /dev/null 2>&1); then
  echo "docs-check-skill.sh: install overwrote a file that was edited by hand" >&2
  exit 1
fi
(cd "$project" && "$tdkd" skill install --agent claude --force > /dev/null)
diff -r "$project/.claude/skills/tdkd" "$skill"

# The printed skill opens with the front matter and carries every file.
printed="$("$tdkd" skill print)"
[ "$(printf '%s\n' "$printed" | head -n 1)" = "---" ] || { echo "docs-check-skill.sh: 'skill print' does not start with the front matter" >&2; exit 1; }
while IFS= read -r file; do
  relative="${file#"$skill"/}"
  # A here-string and not a pipe: grep stops at the first match, and with pipefail the printf that is still writing would fail.
  [ "$relative" = "SKILL.md" ] || grep -qxF "===== $relative =====" <<<"$printed" \
    || { echo "docs-check-skill.sh: 'skill print' lacks $relative" >&2; exit 1; }
done < <(find "$skill" -type f -name '*.md')

# Every broker command that the skill names exists. Only this script asks the broker for help; an agent never runs it.
broker="$(cd "$bin_dir" && pwd)/tdkd-broker"
if [ ! -x "$broker" ]; then
  echo "::notice::$broker is not there, so the broker commands of the skill are not checked"
  exit 0
fi
# An unknown command still prints the help of its parent and exits with 0, so the usage line has to name the whole command.
while IFS= read -r span; do
  read -r -a words <<< "${span#?tdkd-broker}"
  path="tdkd-broker${words[*]:+ ${words[*]}}"
  usage="$("$broker" "${words[@]}" --help | sed -n '/^Usage:/{n;s/^ *//;p;q;}')"
  case "$usage" in
    "$path" | "$path "*) ;;
    *) echo "docs-check-skill.sh: the skill names '$path', which the broker does not have" >&2; exit 1 ;;
  esac
done < <(grep -rhoE '[`]tdkd-broker( [a-z][a-z-]*)*' "$skill" | sort -u)
echo "The skill matches the published programs"
