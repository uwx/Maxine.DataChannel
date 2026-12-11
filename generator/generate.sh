#!/bin/sh
# Regenerates src/Maxine.DataChannel/Native/Rtc.cs from the pinned libdatachannel v0.25.0 headers.
# Requires the .NET SDK. The generator version is pinned by
# ../.config/dotnet-tools.json (ClangSharpPInvokeGenerator 23.1.5).
# See README.md in this directory for details and manual equivalents.
set -eu

cd "$(dirname "$0")/.."

dotnet tool restore

version=$(dotnet tool run ClangSharpPInvokeGenerator -- --version)
case "$version" in
  *23.1.5*) ;;
  *) echo "Expected ClangSharpPInvokeGenerator 23.1.5, got: $version" >&2; exit 1 ;;
esac

dotnet tool run ClangSharpPInvokeGenerator -- @generator/ClangSharpPInvokeGenerator.rsp

echo "Wrote src/Maxine.DataChannel/Native/Rtc.cs"
