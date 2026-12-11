# Regenerates src/Maxine.DataChannel/Native/Rtc.cs from the pinned libdatachannel v0.25.0 headers.
# Requires the .NET SDK. The generator version is pinned by
# ../.config/dotnet-tools.json (ClangSharpPInvokeGenerator 23.1.5).
# See README.md in this directory for details and manual equivalents.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
Push-Location $Root
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed ($LASTEXITCODE)" }

    $version = dotnet tool run ClangSharpPInvokeGenerator -- --version
    if ("$version" -notmatch '23\.1\.5') {
        throw "Expected ClangSharpPInvokeGenerator 23.1.5, got: $version"
    }

    dotnet tool run ClangSharpPInvokeGenerator -- @generator/ClangSharpPInvokeGenerator.rsp
    if ($LASTEXITCODE -ne 0) { throw "ClangSharpPInvokeGenerator failed ($LASTEXITCODE)" }

    Write-Host "Wrote src/Maxine.DataChannel/Native/Rtc.cs"
}
finally {
    Pop-Location
}
