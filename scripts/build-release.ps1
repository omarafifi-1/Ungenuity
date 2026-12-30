[CmdletBinding()]
param(
    [string]$Version = "3.1.0",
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
$testsAssembly = Join-Path $repoRoot "tests\Ungenuity.Tests\bin\Release\net10.0\Ungenuity.Tests.dll"
$windowsTestsProject = Join-Path $repoRoot "tests\Ungenuity.Tests.Windows\Ungenuity.Tests.Windows.csproj"
$windowsTestsAssembly = Join-Path $repoRoot "tests\Ungenuity.Tests.Windows\bin\Release\net10.0-windows\Ungenuity.Tests.Windows.dll"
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
    Write-Host "==> [1/6] Building and running unit tests..." -ForegroundColor Cyan
    & dotnet build $testsProject -c Release /nr:false
    if ($LASTEXITCODE -ne 0) {
        throw "Cross-platform test project build failed with exit code $LASTEXITCODE."
    }

    & dotnet build $windowsTestsProject -c Release /nr:false
    if ($LASTEXITCODE -ne 0) {
        throw "Windows test project build failed with exit code $LASTEXITCODE."
    }

    & dotnet vstest $testsAssembly -- RunConfiguration.CollectSourceInformation=false
    if ($LASTEXITCODE -ne 0) {
        throw "Cross-platform unit tests failed with exit code $LASTEXITCODE."
    }

    & dotnet vstest $windowsTestsAssembly -- RunConfiguration.CollectSourceInformation=false
    if ($LASTEXITCODE -ne 0) {
        throw "Windows unit tests failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "==> [1/6] Skipping unit tests (-SkipTests specified)." -ForegroundColor Yellow
}

# 2. Clean publish and release artifact directories
Write-Host "==> [2/6] Cleaning artifacts/publish/win-x64 and artifacts/release..." -ForegroundColor Cyan
foreach ($dir in @($publishDir, $releaseDir)) {
    if (Test-Path -LiteralPath $dir) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

# 3. Publish single-file self-contained win-x64 binary
Write-Host "==> [3/6] Publishing Ungenuity.App.Avalonia (win-x64 single-file)..." -ForegroundColor Cyan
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
Write-Host "==> [4/6] Verifying publish output invariants..." -ForegroundColor Cyan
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

# 5. Locate ISCC.exe and compile Inno Setup installer
Write-Host "==> [5/6] Compiling Inno Setup installer..." -ForegroundColor Cyan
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

# 6. Generate SHA256SUMS.txt and print release summary
Write-Host "==> [6/6] Generating SHA256SUMS.txt..." -ForegroundColor Cyan
$releaseArtifacts = @($setupExePath)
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
