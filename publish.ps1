param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$OutDir = "artifacts/publish-win-x64"
$ZipPath = "artifacts/GeminiLiveWidget-v$Version-win-x64.zip"

Get-Process GeminiLiveWidget -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$LockedExe = Join-Path $OutDir "GeminiLiveWidget.exe"
if (Test-Path $LockedExe) {
    try {
        Remove-Item -Force $LockedExe -ErrorAction Stop
    } catch {
        $OldExe = Join-Path $OutDir "GeminiLiveWidget.old.$([Guid]::NewGuid().ToString('N').Substring(0,6)).exe"
        Move-Item -Force $LockedExe $OldExe -ErrorAction SilentlyContinue
    }
}
Get-ChildItem -Path $OutDir -Filter "*.old.*.exe" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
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
$FilesToZip = (Get-ChildItem -Path $OutDir -Exclude "*.old.*.exe").FullName
Compress-Archive -Path $FilesToZip -DestinationPath $ZipPath

$hash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  GeminiLiveWidget-v$Version-win-x64.zip" | Set-Content -Path "artifacts/SHA256SUMS.txt" -Encoding ASCII

Write-Host "Published: $ZipPath"
Write-Host "SHA256SUMS.txt generated."
