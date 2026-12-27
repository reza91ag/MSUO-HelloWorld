# Build the Windows x64 native C ABI on Windows.
# Prerequisites: .NET 9 SDK (final servicing version 9.0.321 recommended)
# and Visual Studio C++ desktop build tools / Windows SDK.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'Install the .NET SDK first.'
    }
    dotnet publish src/MSUOClient.Native.csproj -c Release -r win-x64 -o bin/win-x64
    if ($LASTEXITCODE -ne 0) { throw "NativeAOT publish failed: $LASTEXITCODE" }
    $dll = Join-Path $PSScriptRoot 'bin/win-x64/msuo_client.dll'
    if (-not (Test-Path $dll)) { throw "Expected DLL not found: $dll" }
    Write-Host "Native library: $dll"
} finally {
    Pop-Location
}
