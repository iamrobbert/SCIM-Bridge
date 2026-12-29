#!/usr/bin/env bash
# Writes the files of the SCIM-Bridge.Connector.Template repository, from the dotnet new template and template-repository/.
#   templates/generate-template-repository.sh <empty directory> [ScimBridge version]
set -euo pipefail
templates=$(cd "$(dirname "$0")" && pwd)
output=${1:?"usage: $0 <empty directory> [ScimBridge version]"}
version=${2:-$(dotnet msbuild "$templates/../src/ScimBridge.Core" -getProperty:Version)}

if [ -n "$(ls -A "$output" 2>/dev/null)" ]; then
  echo "$output is not empty" >&2
  exit 1
fi

# A private template hive, so the templates installed on this computer stay as they are.
hive=$(mktemp -d)
trap 'rm -rf "$hive"' EXIT
dotnet new install "$templates/ScimBridge.Templates/content/scimbridge-connector" --debug:custom-hive "$hive" >/dev/null
dotnet new scimbridge-connector -n MyTarget -o "$output" --ScimBridgeVersion "$version" --debug:custom-hive "$hive" >/dev/null

extra=$templates/template-repository
cp "$extra/rename.cs" "$templates/../LICENSE" "$output/"
readme=$(mktemp)
{ head -n 1 "$output/README.md"; cat "$extra/README-start.md"; tail -n +2 "$output/README.md"; cat "$extra/README-license.md"; } > "$readme"
cat "$readme" > "$output/README.md"
rm "$readme"
echo "Wrote the template repository for ScimBridge $version to $output"
