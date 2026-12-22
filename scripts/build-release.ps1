[CmdletBinding()]
param(
    [string]$Version = "2.3.0",
    [switch]$SkipTests,
    [string]$EqApoSha256 = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $repoRoot "artifacts\publish\win-x64"
$releaseDir = Join-Path $repoRoot "artifacts\release"
$appProject = Join-Path $repoRoot "src\Ungenuity.App.Avalonia\Ungenuity.App.Avalonia.csproj"
$testsProject = Join-Path $repoRoot "tests\Ungenuity.Tests\Ungenuity.Tests.csproj"
$testsAssembly = Join-Path $repoRoot "tests\Ungenuity.Tests\bin\Release\net10.0-windows\Ungenuity.Tests.dll"
$issPath = Join-Path $repoRoot "installer\Ungenuity.iss"

$normalizedEqApoSha256 = $EqApoSha256.Trim().ToLowerInvariant()
if (-not [string]::IsNullOrEmpty($normalizedEqApoSha256) -and ($normalizedEqApoSha256 -notmatch '^[0-9a-f]{64}$')) {
    throw "Invalid -EqApoSha256 value '$EqApoSha256'. Expected a 64-character hexadecimal SHA-256 hash."
}

$licenseSource = Join-Path $repoRoot "LICENSE"
if (-not (Test-Path -LiteralPath $licenseSource)) {
    $licenseSource = Join-Path $repoRoot "LICENCE"
}
if (-not (Test-Path -LiteralPath $licenseSource)) {
    throw "Could not find LICENSE or LICENCE in repository root '$repoRoot'."
}

function Find-InnoSetupCompiler {
    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        return $cmd.Source
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe")
    )

    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate)) {
            return $candidate
        }
    }

    throw "Could not locate ISCC.exe. Checked PATH, LocalAppData, and Program Files (x86) for Inno Setup 6 and 7."
}

Write-Host "==> Ungenuity Release Build v$Version" -ForegroundColor Cyan

# 1. Run unit tests unless skipped
if (-not $SkipTests) {
    Write-Host "==> [1/7] Building and running unit tests..." -ForegroundColor Cyan
    & dotnet build $testsProject -c Release /nr:false
    if ($LASTEXITCODE -ne 0) {
        throw "Test project build failed with exit code $LASTEXITCODE."
    }

    & dotnet vstest $testsAssembly
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "==> [1/7] Skipping unit tests (-SkipTests specified)." -ForegroundColor Yellow
}

# 2. Clean publish and release artifact directories
Write-Host "==> [2/7] Cleaning artifacts/publish/win-x64 and artifacts/release..." -ForegroundColor Cyan
foreach ($dir in @($publishDir, $releaseDir)) {
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

# 3. Publish single-file self-contained win-x64 binary
Write-Host "==> [3/7] Publishing Ungenuity.App.Avalonia (win-x64 single-file)..." -ForegroundColor Cyan
& dotnet publish $appProject `
    -c Release `
    -f net10.0-windows `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugSymbols=false `
    -p:DebugType=none `
    -p:Version=$Version `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

# 4. Assert publish output invariants
Write-Host "==> [4/7] Verifying publish output invariants..." -ForegroundColor Cyan
$publishedExe = Join-Path $publishDir "Ungenuity.exe"
if (-not (Test-Path -LiteralPath $publishedExe)) {
    throw "Expected published executable not found at '$publishedExe'."
}

$pdbFiles = @(Get-ChildItem -Path $publishDir -Recurse -Filter "*.pdb" -File)
if ($pdbFiles.Count -gt 0) {
    $pdbList = ($pdbFiles | ForEach-Object { $_.FullName }) -join ", "
    throw "Publish directory contains unexpected .pdb files: $pdbList"
}

$svvFiles = @(Get-ChildItem -Path $publishDir -Recurse -Filter "SoundVolumeView*" -File)
if ($svvFiles.Count -gt 0) {
    $svvList = ($svvFiles | ForEach-Object { $_.FullName }) -join ", "
    throw "Publish directory contains unexpected SoundVolumeView binaries: $svvList"
}

# 5. Build portable zip archive
Write-Host "==> [5/7] Building portable ZIP archive..." -ForegroundColor Cyan
$portableZipName = "Ungenuity-v$Version-win-x64-portable.zip"
$portableZipPath = Join-Path $releaseDir $portableZipName
$portableStageDir = Join-Path $releaseDir "_portable-stage"

if (Test-Path -LiteralPath $portableStageDir) {
    Remove-Item -LiteralPath $portableStageDir -Recurse -Force
}
New-Item -ItemType Directory -Path $portableStageDir -Force | Out-Null

try {
    Copy-Item -Path (Join-Path $publishDir "*") -Destination $portableStageDir -Recurse -Force
    Copy-Item -LiteralPath $licenseSource -Destination (Join-Path $portableStageDir "LICENSE") -Force

    $portableNotes = @(
        "Ungenuity v$Version (Portable Windows x64)"
        "============================================"
        ""
        "Quick Start:"
        "  Run Ungenuity.exe directly. User profiles and application logs are stored in %AppData%\Ungenuity\."
        ""
        "Windows Spatial Audio (SoundVolumeView):"
        "  SoundVolumeView is not bundled in this archive. To enable in-app DTS Headphone:X and"
        "  Windows Sonic switching, download NirSoft's 64-bit SoundVolumeView zip from:"
        "    https://www.nirsoft.net/utils/sound_volume_view.html"
        "  and extract the full archive contents into a Tools\SoundVolumeView\ folder next to Ungenuity.exe:"
        "    <portable-folder>\Tools\SoundVolumeView\SoundVolumeView.exe"
        ""
        "Optional Audio DSP (Equalizer APO + RNNoise):"
        "  - Equalizer APO 1.4.2 (required for Software EQ, HeSuVi & Mic DSP):"
        "      https://sourceforge.net/projects/equalizerapo/files/1.4.2/"
        "  - RNNoise VST2 v1.22 (optional AI Noise Suppression):"
        "      https://github.com/werman/noise-suppression-for-voice/releases/tag/v1.22"
        "    Place the 64-bit VST2 DLL (rnnoise_mono.dll) in C:\Program Files\EqualizerAPO\VSTPlugins\"
    ) -join "`r`n"

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText((Join-Path $portableStageDir "PORTABLE.txt"), $portableNotes + "`r`n", $utf8NoBom)

    Compress-Archive -Path (Join-Path $portableStageDir "*") -DestinationPath $portableZipPath -CompressionLevel Optimal -Force
}
finally {
    if (Test-Path -LiteralPath $portableStageDir) {
        Remove-Item -LiteralPath $portableStageDir -Recurse -Force
    }
}

# 6. Locate ISCC.exe and compile Inno Setup installer
Write-Host "==> [6/7] Compiling Inno Setup installer..." -ForegroundColor Cyan
$isccPath = Find-InnoSetupCompiler
Write-Host "    Using ISCC: $isccPath"

$isccArgs = @(
    "/Qp",
    "/DMyAppVersion=$Version"
)
if (-not [string]::IsNullOrEmpty($normalizedEqApoSha256)) {
    $isccArgs += "/DEqApoSha256=$normalizedEqApoSha256"
}
$isccArgs += $issPath

& $isccPath @isccArgs
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE."
}

$setupExeName = "Ungenuity-Setup-v$Version-win-x64.exe"
$setupExePath = Join-Path $releaseDir $setupExeName
if (-not (Test-Path -LiteralPath $setupExePath)) {
    throw "Expected installer executable not found at '$setupExePath'."
}

# 7. Generate SHA256SUMS.txt and print release summary
Write-Host "==> [7/7] Generating SHA256SUMS.txt..." -ForegroundColor Cyan
$releaseArtifacts = @($setupExePath, $portableZipPath)
$checksumLines = New-Object System.Collections.Generic.List[string]
$summaryRows = New-Object System.Collections.Generic.List[object]

foreach ($artifactPath in $releaseArtifacts) {
    $fileInfo = Get-Item -LiteralPath $artifactPath
    $hash = (Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines.Add("$hash  $($fileInfo.Name)")
    $summaryRows.Add([PSCustomObject]@{
        Artifact = $fileInfo.Name
        SizeMB   = [Math]::Round($fileInfo.Length / 1MB, 2)
        Bytes    = $fileInfo.Length
        SHA256   = $hash
    })
}

$shaSumsPath = Join-Path $releaseDir "SHA256SUMS.txt"
$utf8NoBomOutput = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($shaSumsPath, $checksumLines, $utf8NoBomOutput)

Write-Host ""
Write-Host "Release artifacts created in: $releaseDir" -ForegroundColor Green
$summaryRows | Format-Table -AutoSize
Write-Host "Checksums written to: $shaSumsPath" -ForegroundColor Green
