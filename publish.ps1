# Builds a self-contained, single-file Winamplay.exe into .\publish
# The result runs on any 64-bit Windows 10/11 PC without installing .NET.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Remove-Item -Recurse -Force "$root\publish" -ErrorAction SilentlyContinue
dotnet publish "$root\Winamplay\Winamplay.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o "$root\publish"
Get-ChildItem "$root\publish" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
