#!/usr/bin/env bash
set -euo pipefail

RAW_VERSION="${1:?Usage: extract-release-notes.sh <version> [output-file] [changelog-file]}"
VERSION="${RAW_VERSION#v}"
BASE_VERSION="${VERSION%%-*}"
OUTPUT_FILE="${2:-artifacts/release-notes.md}"

if [ -n "${3:-}" ]; then
  CHANGELOG_FILE="$3"
elif [ -n "${CHANGELOG_FILE:-}" ]; then
  CHANGELOG_FILE="$CHANGELOG_FILE"
elif [ -f "CHANGELOG.md" ]; then
  CHANGELOG_FILE="CHANGELOG.md"
else
  CHANGELOG_FILE="CHANGELOG.en.md"
fi

extract_section() {
  local target="$1"
  [ -f "$CHANGELOG_FILE" ] || return 0
  awk -v ver="$target" '
    { sub(/\r$/, "") }
    index($0, "## [" ver "]") == 1 {
      rest = substr($0, length("## [" ver "]") + 1)
      if (rest == "" || rest ~ /^[[:space:]]/) {
        found = 1
        next
      }
    }
    found && ($0 ~ /^## \[/ || $0 ~ /^\[[^]]+\]:[[:space:]]*https?:\/\//) {
      exit
    }
    found {
      lines[++n] = $0
    }
    END {
      start = 1
      while (start <= n && lines[start] ~ /^[[:space:]]*$/) start++
      end = n
      while (end >= start && lines[end] ~ /^[[:space:]]*$/) end--
      for (i = start; i <= end; i++) print lines[i]
    }
  ' "$CHANGELOG_FILE"
}

NOTES="$(extract_section "$VERSION")"

if [ -z "$NOTES" ] && [ "$VERSION" != "$BASE_VERSION" ]; then
  NOTES="$(extract_section "Unreleased")"
  if [ -z "$NOTES" ]; then
    NOTES="$(extract_section "未发布")"
  fi
  if [ -z "$NOTES" ]; then
    NOTES="$(extract_section "$BASE_VERSION")"
  fi
fi

if [ -z "$NOTES" ]; then
  CURRENT_REF="HEAD"
  if git rev-parse -q --verify "refs/tags/v${VERSION}" >/dev/null 2>&1; then
    CURRENT_REF="refs/tags/v${VERSION}"
  fi
  PREV_TAG="$(git describe --tags --abbrev=0 "${CURRENT_REF}^" 2>/dev/null || true)"
  if [ -n "$PREV_TAG" ]; then
    NOTES="$(git log "${PREV_TAG}..${CURRENT_REF}" --no-merges --pretty=format:'- %s (%h)')"
  else
    NOTES="$(git log "${CURRENT_REF}" -n 20 --no-merges --pretty=format:'- %s (%h)')"
  fi
fi

mkdir -p "$(dirname "$OUTPUT_FILE")"
printf '%s\n' "$NOTES" > "$OUTPUT_FILE"
