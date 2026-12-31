#!/bin/sh
# Tokenpath (LLM Inference Performance Lab) on Linux: builds the app if anything changed, then opens it.
#
#   ./start-labs.sh                opens Start here (Setup first while something blocks Lab 1)
#   ./start-labs.sh calculator     opens the Calculator
#   ./start-labs.sh observe        opens Observe (the Observatory)
#   ./start-labs.sh lab5           opens a lab: lab1 ... lab12 (or setup)
#
# The labs run in this machine's bash; on Windows, start-labs.cmd runs them in WSL.
cd "$(dirname -- "$(readlink -f -- "$0")")" || exit 1

if ! dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  echo "Tokenpath needs the .NET 10 SDK: https://dotnet.microsoft.com/download"
  exit 1
fi

app=src/InferenceLabs/bin/Release/net10.0/InferenceLabs
# Already open, by you? (The folder's name is escaped: pgrep reads a regular expression.)
pat=$(printf '%s' "$(pwd)/$app" | sed 's/[][\.*^$(){}+?|]/\\&/g')
if pgrep -u "$(id -u)" -f -x -- "$pat( .*)?" >/dev/null 2>&1; then
  echo "Tokenpath is already open: use that window, or close it and run start-labs.sh again"
  echo "so it can rebuild with any changes."
  exit 0
fi

echo "Building Tokenpath (the first build takes about a minute; after that, seconds)..."
if ! dotnet build src/InferenceLabs/InferenceLabs.csproj -c Release -v q -nologo; then
  echo
  echo "The build failed: the errors are above."
  exit 1
fi

page=$1
[ "$page" = observatory ] && page=observe
# The window opens in a session of its own (setsid -f), so this terminal is free and closing it leaves the app open.
# The app reads nothing from the terminal (with the terminal as its input, .NET would adjust it whenever a lab starts
# a command, and an app in the background is stopped for that). Its messages, if it fails to start, go to a log.
mkdir -p runs
log="$(pwd)/runs/tokenpath.log"
echo "--- $(date '+%Y-%m-%d %H:%M:%S') ./start-labs.sh $page" >> "$log"
if [ -n "$page" ]; then
  setsid -f "$(pwd)/$app" --lab "$page" < /dev/null >> "$log" 2>&1
else
  setsid -f "$(pwd)/$app" < /dev/null >> "$log" 2>&1
fi
echo "Opening Tokenpath. If no window appears, see $log"
