#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
chrome="${CHROME_BIN:-google-chrome}"
if [[ "$(uname)" == Darwin && -z "${CHROME_BIN:-}" ]]; then
  chrome="/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
fi
profile=$(mktemp -d)
trap 'rm -rf "$profile"' EXIT
dom=$("$chrome" --headless --disable-background-networking --no-first-run --user-data-dir="$profile" \
  --virtual-time-budget=2000 --dump-dom "file://$PWD/tests/widget-markdown.html")
grep '<output id="result">' <<< "$dom"
grep -q '<output id="result">PASS</output>' <<< "$dom"
