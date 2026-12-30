$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist\win-x64"

if (Test-Path $dist) {
    Remove-Item $dist -Recurse -Force
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

Write-Host "Restore..." -ForegroundColor Cyan
dotnet restore (Join-Path $root "FileDateRenamer.sln")

Write-Host "Publish Console..." -ForegroundColor Cyan
dotnet publish `
    (Join-Path $root "src\FileDateRenamer.Console\FileDateRenamer.Console.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $dist

Write-Host "Publish Admin..." -ForegroundColor Cyan
dotnet publish `
    (Join-Path $root "src\FileDateRenamer.Admin\FileDateRenamer.Admin.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $dist

Copy-Item (Join-Path $root "appsettings.sample.json") (Join-Path $dist "appsettings.json") -Force
Copy-Item (Join-Path $root "Help") (Join-Path $dist "Help") -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $dist "Logs") -Force | Out-Null

Write-Host ""
Write-Host "Publication terminée :" -ForegroundColor Green
Write-Host $dist -ForegroundColor Green
Write-Host ""
Write-Host "Lancer FileDateRenamer.Admin.exe pour l'utilisateur."
