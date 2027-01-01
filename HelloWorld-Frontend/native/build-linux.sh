#!/usr/bin/env bash
# Build the native C ABI on Linux x64. Requires .NET 9, clang and zlib development files.
set -euo pipefail
cd "$(dirname "$0")"
dotnet publish src/MSUOClient.Native.csproj -c Release -r linux-x64 -o bin/linux-x64
test -f bin/linux-x64/msuo_client.so
echo "Native library: $(pwd)/bin/linux-x64/msuo_client.so"
