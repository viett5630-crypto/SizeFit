$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$DotnetLocal = Join-Path $Root ".dotnet\dotnet.exe"
$Dotnet = if (Test-Path $DotnetLocal) { $DotnetLocal } else { "dotnet" }

$Csproj = Join-Path $Root "src\SizeFit\SizeFit.csproj"
$QpdfVersion = "12.4.3"
$QpdfDirName = "qpdf-$QpdfVersion-mingw64"
$QpdfZip = Join-Path $Root "tools\$QpdfDirName.zip"
$QpdfBin = Join-Path $Root "tools\$QpdfDirName\bin"
$OutDir = Join-Path $Root "dist\SizeFit-v0.3.0-win-x64"
$ZipPath = Join-Path $Root "dist\SizeFit-v0.3.0-win-x64.zip"
$SumsPath = Join-Path $Root "dist\SHA256SUMS.txt"

if (Test-Path $DotnetLocal) {
    $TempBuildRoot = Join-Path $env:TEMP "SizeFit-build"
    $env:DOTNET_CLI_HOME = Join-Path $TempBuildRoot "dotnet-home"
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:NUGET_PACKAGES = Join-Path $Root ".nuget"
    $env:APPDATA = Join-Path $TempBuildRoot "appdata"
    $env:LOCALAPPDATA = Join-Path $TempBuildRoot "localappdata"
}

# Bootstrap qpdf portable binaries if missing (e.g., on fresh GitHub clone / CI)
if (-not (Test-Path (Join-Path $QpdfBin "qpdf.exe"))) {
    New-Item -ItemType Directory -Force -Path (Join-Path $Root "tools") | Out-Null
    $qpdfUrl = "https://github.com/qpdf/qpdf/releases/download/v$QpdfVersion/$QpdfDirName.zip"
    Write-Output "Downloading $qpdfUrl ..."
    curl.exe -L --fail -o $QpdfZip $qpdfUrl
    if ($LASTEXITCODE -ne 0) { throw "Failed to download qpdf $QpdfVersion" }
    Expand-Archive -Path $QpdfZip -DestinationPath (Join-Path $Root "tools") -Force
}

if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$LocalCache = Join-Path $Root ".nuget"
if ((Test-Path $LocalCache) -and (Test-Path $DotnetLocal)) {
    & $Dotnet restore $Csproj -r win-x64 --source $LocalCache
    if ($LASTEXITCODE -ne 0) {
        & $Dotnet restore $Csproj -r win-x64 --source https://api.nuget.org/v3/index.json
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE" }
    }
} else {
    & $Dotnet restore $Csproj -r win-x64
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE" }
}

& $Dotnet publish $Csproj -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $OutDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$TargetQpdfDir = Join-Path $OutDir "qpdf"
New-Item -ItemType Directory -Force -Path $TargetQpdfDir | Out-Null

$qpdfFiles = @(
    "qpdf.exe",
    "qpdf30.dll",
    "libgcc_s_seh-1.dll",
    "libstdc++-6.dll",
    "libwinpthread-1.dll"
)
foreach ($f in $qpdfFiles) {
    Copy-Item (Join-Path $QpdfBin $f) (Join-Path $TargetQpdfDir $f) -Force
}

Copy-Item (Join-Path $Root "packaging\README.txt") (Join-Path $OutDir "README.txt") -Force
Copy-Item (Join-Path $Root "packaging\THIRD_PARTY_NOTICES.txt") (Join-Path $OutDir "THIRD_PARTY_NOTICES.txt") -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($OutDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$zipHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$zipName = [IO.Path]::GetFileName($ZipPath)
[IO.File]::WriteAllText($SumsPath, "$zipHash  $zipName`r`n", (New-Object Text.UTF8Encoding($false)))

Write-Output "Published folder: $OutDir"
Write-Output "Portable ZIP: $ZipPath ($((Get-Item $ZipPath).Length.ToString('N0')) bytes)"
Write-Output "SHA-256: $zipHash  $zipName"
