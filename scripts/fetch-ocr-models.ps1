[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $repoRoot 'src\FokusShot\Translation\ocr-models.json'
$outputDir = Join-Path $repoRoot 'src\FokusShot\Assets\ocr'

if (-not (Test-Path $manifestPath)) {
    throw "OCR model manifest not found: $manifestPath"
}

$manifest = Get-Content -Path $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

function Get-FileSha256Lower([string]$path) {
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Compress-FileGzip([string]$sourcePath, [string]$destGzPath) {
    $tempGz = "$destGzPath.tmp"
    if (Test-Path $tempGz) {
        Remove-Item -Path $tempGz -Force
    }

    $inStream = [System.IO.File]::OpenRead($sourcePath)
    try {
        $outStream = [System.IO.File]::Create($tempGz)
        try {
            $gzip = New-Object System.IO.Compression.GZipStream(
                $outStream,
                [System.IO.Compression.CompressionLevel]::Optimal)
            try {
                $inStream.CopyTo($gzip)
            }
            finally {
                $gzip.Dispose()
            }
        }
        finally {
            $outStream.Dispose()
        }
    }
    finally {
        $inStream.Dispose()
    }

    if (Test-Path $destGzPath) {
        Remove-Item -Path $destGzPath -Force
    }
    Move-Item -Path $tempGz -Destination $destGzPath -Force
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

foreach ($model in $manifest.models) {
    $gzPath = Join-Path $outputDir $model.resourceName
    $stampPath = "$gzPath.sha256"
    $expectedHash = $model.sha256.Trim().ToLowerInvariant()

    if (-not $Force -and (Test-Path $gzPath) -and ((Get-Item $gzPath).Length -gt 0) -and (Test-Path $stampPath)) {
        $recordedHash = (Get-Content -Path $stampPath -Raw -Encoding UTF8).Trim().ToLowerInvariant()
        if ($recordedHash -eq $expectedHash) {
            $gzMb = [math]::Round((Get-Item $gzPath).Length / 1MB, 2)
            Write-Host "[OK] $($model.id): $($model.resourceName) ($gzMb MB)" -ForegroundColor Green
            continue
        }
    }

    $tempRaw = Join-Path $outputDir "$($model.fileName).download"
    if (Test-Path $tempRaw) {
        Remove-Item -Path $tempRaw -Force
    }

    Write-Host "[DL] Downloading $($model.id) ($($model.fileName))..." -ForegroundColor Cyan
    try {
        $prevProgress = $ProgressPreference
        $ProgressPreference = 'SilentlyContinue'
        try {
            Invoke-WebRequest -Uri $model.url -OutFile $tempRaw -UseBasicParsing -MaximumRedirection 10
        }
        finally {
            $ProgressPreference = $prevProgress
        }

        $actualHash = Get-FileSha256Lower $tempRaw
        if ($actualHash -ne $expectedHash) {
            throw "SHA-256 mismatch for $($model.fileName): expected $expectedHash, got $actualHash"
        }

        Write-Host "[GZ] Compressing $($model.fileName) -> $($model.resourceName)..." -ForegroundColor DarkCyan
        Compress-FileGzip $tempRaw $gzPath
        Set-Content -Path $stampPath -Value $expectedHash -Encoding ASCII -NoNewline

        $rawMb = [math]::Round((Get-Item $tempRaw).Length / 1MB, 2)
        $gzMb = [math]::Round((Get-Item $gzPath).Length / 1MB, 2)
        Write-Host "[OK] $($model.id): $rawMb MB raw -> $gzMb MB gz" -ForegroundColor Green
    }
    finally {
        if (Test-Path $tempRaw) {
            Remove-Item -Path $tempRaw -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host "All PP-OCRv5 models ready in $outputDir" -ForegroundColor Green
