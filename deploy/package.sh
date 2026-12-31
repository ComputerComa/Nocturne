#!/bin/sh
# Builds dist/nocturne-VERSION-linux-x64.tar.gz, which holds the program and the scripts. Needs the .NET 10 SDK.
set -eu
cd "$(dirname "$(readlink -f "$0")")/.."
version=$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' src/Nocturne/Nocturne.csproj)
name=nocturne-$version-linux-x64
rm -rf "dist/$name"
mkdir -p "dist/$name"
dotnet publish src/Nocturne -c Release -r linux-x64 --self-contained -p:DebugType=none -o "dist/$name/app"
echo "$version" > "dist/$name/VERSION"
cp -r deploy "dist/$name/deploy"
cp README.md "dist/$name/"
tar czf "dist/$name.tar.gz" -C dist "$name"
(cd dist && sha256sum "$name.tar.gz")
