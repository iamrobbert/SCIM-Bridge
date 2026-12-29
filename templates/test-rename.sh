#!/usr/bin/env bash
# Checks that both ways to start a connector give the same files:
# the template repository plus rename.cs, and dotnet new.
set -euo pipefail
templates=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

"$templates/generate-template-repository.sh" "$work/renamed" 1.2.3
(cd "$work/renamed" && dotnet run rename.cs Acme)

dotnet new install "$templates/ScimBridge.Templates/content/scimbridge-connector" --debug:custom-hive "$work/hive" >/dev/null
dotnet new scimbridge-connector -n Acme -o "$work/created" --ScimBridgeVersion 1.2.3 --debug:custom-hive "$work/hive" >/dev/null

diff -r "$work/created" "$work/renamed"
echo "The renamed template repository matches dotnet new."
