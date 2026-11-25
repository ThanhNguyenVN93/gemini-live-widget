param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$OutDir = "artifacts/publish-win-x64"
$ZipPath = "artifacts/GeminiLiveWidget-v$Version-win-x64.zip"

if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -ItemType Directory -Force -Path "artifacts" | Out-Null

dotnet publish src/GeminiLiveWidget/GeminiLiveWidget.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version `
    -o $OutDir

if (Test-Path $ZipPath) { Remove-Item -Force $ZipPath }
Compress-Archive -Path "$OutDir/*" -DestinationPath $ZipPath

$hash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  GeminiLiveWidget-v$Version-win-x64.zip" | Set-Content -Path "artifacts/SHA256SUMS.txt" -Encoding ASCII

Write-Host "Published: $ZipPath"
Write-Host "SHA256SUMS.txt generated."
