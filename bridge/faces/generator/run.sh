#!/usr/bin/env bash
# The faces, from the pinned RynthCore (bridge/patches/apply.sh first):
#   faces/generator/run.sh [--check | --why <carried file>]
# 1. builds the engine (no AOT, any OS) and asks MSBuild for its compile list and references;
# 2. runs faces-generator: the carried files, the copied, carved and stubbed code in
#    third_party/build/faces-gen (never committed), and faces/carried.txt and faces/boundary.txt
#    (with --check, it fails if either changed instead of writing them);
# 3. builds the faces assembly, faces/RynthCore.Faces.csproj.
set -euo pipefail
here="$(cd "$(dirname "$0")/../.." && pwd)"
tp="$(cd "$here/.." && pwd)/third_party"
eng="$tp/RynthCore/src/RynthCore.Engine"
out="$tp/build/faces-gen"
lists="$tp/build/faces-lists"
mkdir -p "$lists"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 NUGET_PACKAGES="$tp/nuget"
props=(-p:EnableWindowsTargeting=true -p:PublishAot=false "-p:ArtifactsPath=$tp/build/art-engine")
dotnet build "$eng/RynthCore.Engine.csproj" "${props[@]}" -nologo -v:q >/dev/null
dotnet msbuild "$eng/RynthCore.Engine.csproj" "${props[@]}" -getItem:Compile > "$lists/files.json"
dotnet msbuild "$eng/RynthCore.Engine.csproj" "${props[@]}" -t:ResolveAssemblyReferences -getItem:ReferencePath > "$lists/refs.json"
dotnet build "$here/faces/generator/generator.csproj" -c Release --artifacts-path "$tp/build/art-faces-generator" -nologo -v:q >/dev/null
dotnet "$tp/build/art-faces-generator/bin/generator/release/faces-generator.dll" --engine "$eng" \
  --files "$lists/files.json" --refs "$lists/refs.json" --manifest "$here/faces/faces.toml" \
  --facade "$here/faces/facade" --gen "$out" --lists "$here/faces" "$@"
case " $* " in *" --why "*) exit 0 ;; esac
if [ -f "$here/faces/RynthCore.Faces.csproj" ]; then
  dotnet build "$here/faces/RynthCore.Faces.csproj" -p:EnableWindowsTargeting=true \
    --artifacts-path "$tp/build/art-faces" -nologo -v:q
fi
