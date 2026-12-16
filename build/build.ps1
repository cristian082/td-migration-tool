<#
.SYNOPSIS
  Compila, testa e impacchetta TD Migration Tool (Windows x64, portatile, file singolo).
.EXAMPLE
  ./build/build.ps1                    # Release completa in .\artifacts
  ./build/build.ps1 -SkipTests
  ./build/build.ps1 -Sign -CertPath C:\cert\td.pfx   # firma (richiede certificato valido)
#>
param(
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$Sign,
    [string]$CertPath = $env:TD_SIGN_CERT_PATH,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$art = Join-Path $root "artifacts"
$pub = Join-Path $art "publish"
Remove-Item $art -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $pub | Out-Null

[xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
Write-Host "TD Migration Tool $version – build $Configuration" -ForegroundColor Cyan

dotnet build (Join-Path $root "TD.Migration.sln") -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Compilazione non riuscita" }

if (-not $SkipTests) {
    $env:TD_TEST_RESULTS = Join-Path $art "test-results.txt"
    dotnet run --project (Join-Path $root "tests/TD.Migration.Tests") -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Test automatici non superati" }
}

$common = @("-c", $Configuration, "-r", "win-x64", "--self-contained", "true",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true", "-p:DebugType=embedded")
dotnet publish (Join-Path $root "src/TD.Migration.App") @common -o $pub
if ($LASTEXITCODE -ne 0) { throw "Pubblicazione dell'interfaccia non riuscita" }
dotnet publish (Join-Path $root "src/TD.Migration.Cli") @common -o $pub
if ($LASTEXITCODE -ne 0) { throw "Pubblicazione della riga di comando non riuscita" }
Get-ChildItem $pub -Filter *.pdb | Remove-Item -Force

if ($Sign) {
    if (-not $CertPath -or -not (Test-Path $CertPath)) { throw "Firma richiesta ma certificato non trovato: impostare -CertPath o TD_SIGN_CERT_PATH" }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe non trovato (installare Windows SDK)" }
    foreach ($exe in Get-ChildItem $pub -Filter *.exe) {
        & $signtool.FullName sign /f $CertPath /p $env:TD_SIGN_CERT_PASSWORD /fd SHA256 /tr $TimestampUrl /td SHA256 $exe.FullName
        if ($LASTEXITCODE -ne 0) { throw "Firma non riuscita: $($exe.Name)" }
    }
    Write-Host "Eseguibili firmati." -ForegroundColor Green
} else {
    Write-Host "Eseguibili NON firmati digitalmente (nessun certificato configurato)." -ForegroundColor Yellow
}

Copy-Item (Join-Path $root "docs/user/GUIDA_UTENTE.md") $pub
Copy-Item (Join-Path $root "docs/user/LIMITAZIONI_NOTE.md") $pub
Copy-Item (Join-Path $root "THIRD_PARTY_NOTICES.md") $pub
Copy-Item (Join-Path $root "CHANGELOG.md") $pub

$zip = Join-Path $art "TD-Migration-Tool-$version-win-x64.zip"
Compress-Archive -Path (Join-Path $pub "*") -DestinationPath $zip
$sums = Join-Path $art "SHA256SUMS.txt"
Get-ChildItem $pub -Filter *.exe | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } | Set-Content $sums
"{0}  {1}" -f (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower(), (Split-Path $zip -Leaf) | Add-Content $sums
Write-Host "Pacchetto: $zip" -ForegroundColor Green
Get-Content $sums
