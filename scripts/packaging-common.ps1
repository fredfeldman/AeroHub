# Shared helpers for the packaging scripts. Dot-source this file.

# Runs a native command and throws if it exits non-zero. $ErrorActionPreference = 'Stop'
# does not cover native executables, so without this a failed build would be packaged anyway.
function Invoke-Native {
    param(
        [Parameter(Mandatory, Position = 0)][string]$FilePath,
        [Parameter(ValueFromRemainingArguments)][string[]]$Arguments
    )

    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$FilePath $($Arguments -join ' ')' failed with exit code $LASTEXITCODE."
    }
}

function Build-AeroHubFrontend {
    param([Parameter(Mandatory)][string]$FrontendRoot)

    Write-Host 'Building frontend...'
    Push-Location $FrontendRoot
    try {
        # npm ci installs exactly what package-lock.json pins and never rewrites it.
        Invoke-Native npm ci
        Invoke-Native npm run build
    }
    finally {
        Pop-Location
    }
}

function Copy-AeroHubFrontend {
    param(
        [Parameter(Mandatory)][string]$FrontendRoot,
        [Parameter(Mandatory)][string]$WebRoot
    )

    $dist = Join-Path $FrontendRoot 'dist'
    if (-not (Test-Path (Join-Path $dist 'index.html'))) {
        throw "Frontend build output not found at $dist."
    }

    New-Item -ItemType Directory -Force -Path $WebRoot | Out-Null
    Copy-Item -Recurse -Force (Join-Path $dist '*') $WebRoot
}
