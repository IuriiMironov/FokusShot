[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidateSet('All', 'Setup', 'Portable')]
    [string]$Variant = 'All',
    [string]$IsccPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'src\FokusShot\FokusShot.csproj'
$issPath = Join-Path $repoRoot 'installer\FokusShot.iss'
$fetchOcrScript = Join-Path $PSScriptRoot 'fetch-ocr-models.ps1'

function Resolve-IsccPath {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (Test-Path $ExplicitPath) {
            return (Resolve-Path $ExplicitPath).Path
        }
        throw "ISCC.exe not found at explicit path: $ExplicitPath"
    }

    $fromPath = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if (-not [string]::IsNullOrWhiteSpace($fromPath)) {
        return $fromPath
    }

    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    return $null
}

if (-not (Test-Path $csprojPath)) {
    throw "Project file not found: $csprojPath"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path $csprojPath -Raw -Encoding UTF8
    $versionNode = $csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($versionNode)) {
        throw "Could not read <Version> from $csprojPath"
    }
    $Version = $versionNode.Trim()
}

$cleanVersion = $Version.Trim() -replace '^[vV]', ''
if ($cleanVersion -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z\.-]+)?$') {
    throw "Invalid version format: '$Version'. Expected SemVer like 1.1.0."
}

if (Test-Path $fetchOcrScript) {
    & $fetchOcrScript
}
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$releaseDir = Join-Path $artifactsRoot 'release'
$stagingRoot = Join-Path $artifactsRoot 'staging'
$stageDir = Join-Path $stagingRoot 'self-contained'

$buildPortable = $Variant -eq 'All' -or $Variant -eq 'Portable'
$buildSetup = $Variant -eq 'All' -or $Variant -eq 'Setup'

$resolvedIscc = $null
if ($buildSetup) {
    if (-not (Test-Path $issPath)) {
        throw "Inno Setup script not found: $issPath"
    }
    $resolvedIscc = Resolve-IsccPath -ExplicitPath $IsccPath
    if ([string]::IsNullOrWhiteSpace($resolvedIscc)) {
        throw "Inno Setup 6 (ISCC.exe) was not found. Install Inno Setup 6 (e.g. 'winget install JRSoftware.InnoSetup') or pass -Variant Portable."
    }
}

New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
if (Test-Path $stagingRoot) {
    Remove-Item -Path $stagingRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$builtArtifacts = @()

try {
    Write-Host "Publishing self-contained win-x64 v$cleanVersion -> $stageDir" -ForegroundColor Cyan

    $publishArgs = @(
        'publish', $csprojPath,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        "-p:Version=$cleanVersion",
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $stageDir,
        '--nologo'
    )

    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    # Strip C++ linker import libraries (*.lib) copied by Microsoft.ML.OnnxRuntime NuGet.
    Get-ChildItem -Path $stageDir -Filter '*.lib' -File -ErrorAction SilentlyContinue | Remove-Item -Force

    if ($buildPortable) {
        $portableZipName = "FokusShot-v$cleanVersion-win-x64-portable.zip"
        $portableZipPath = Join-Path $releaseDir $portableZipName
        if (Test-Path $portableZipPath) {
            Remove-Item -Path $portableZipPath -Force
        }

        Write-Host "Packing Portable -> $portableZipPath" -ForegroundColor Cyan
        Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $portableZipPath -Force
        $builtArtifacts += Get-Item -Path $portableZipPath
    }

    if ($buildSetup) {
        $setupBaseName = "FokusShot-v$cleanVersion-win-x64-Setup"
        $setupExePath = Join-Path $releaseDir "$setupBaseName.exe"
        if (Test-Path $setupExePath) {
            Remove-Item -Path $setupExePath -Force
        }

        Write-Host "Building Installer -> $setupExePath" -ForegroundColor Cyan
        & $resolvedIscc `
            "/DAppVersion=$cleanVersion" `
            "/DSourceDir=$stageDir" `
            "/DOutputDir=$releaseDir" `
            "/DOutputBaseName=$setupBaseName" `
            $issPath
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC.exe failed with exit code $LASTEXITCODE"
        }

        if (-not (Test-Path $setupExePath)) {
            throw "Expected installer output not found: $setupExePath"
        }

        $builtArtifacts += Get-Item -Path $setupExePath
    }

    $expectedNames = @(
        "FokusShot-v$cleanVersion-win-x64-Setup.exe",
        "FokusShot-v$cleanVersion-win-x64-portable.zip"
    )
    $allArtifacts = Get-ChildItem -Path $releaseDir -File |
        Where-Object { $expectedNames -contains $_.Name } |
        Sort-Object Name

    if ($allArtifacts.Count -gt 0) {
        $sumLines = foreach ($artifact in $allArtifacts) {
            $hash = Get-FileHash -Path $artifact.FullName -Algorithm SHA256
            "$($hash.Hash.ToLowerInvariant())  $($artifact.Name)"
        }
        $sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
        Set-Content -Path $sumsPath -Value $sumLines -Encoding UTF8
        Write-Host "Wrote checksums: $sumsPath" -ForegroundColor Green
    }

    Write-Host ""
    Write-Host "Release artifacts ready in $releaseDir" -ForegroundColor Green
    $builtArtifacts | ForEach-Object {
        $mb = [math]::Round($_.Length / 1MB, 2)
        Write-Host "  - $($_.Name) ($mb MB)"
    }
}
finally {
    if (Test-Path $stagingRoot) {
        Remove-Item -Path $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
