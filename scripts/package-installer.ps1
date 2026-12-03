param(
    [string]$Configuration = 'Release',
    [string]$OutputRoot = 'release/installer',
    [string]$Runtime = 'win-x64',
    [switch]$SkipInstallerCompiler
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging-common.ps1')

$repoRoot = Split-Path -Parent $PSScriptRoot
$backendProject = Join-Path $repoRoot 'src/backend/AeroHub.Api/AeroHub.Api.csproj'
$frontendRoot = Join-Path $repoRoot 'src/frontend/AeroHub.Web'
$outputPath = Join-Path $repoRoot $OutputRoot
$publishPath = Join-Path $outputPath 'publish'

Push-Location $repoRoot
try {
    Build-AeroHubFrontend -FrontendRoot $frontendRoot

    if (Test-Path $outputPath) {
        Remove-Item -Recurse -Force $outputPath
    }
    New-Item -ItemType Directory -Force -Path $publishPath | Out-Null

    Write-Host 'Publishing self-contained backend...'
    Invoke-Native dotnet publish $backendProject `
        --configuration $Configuration `
        --runtime $Runtime `
        --self-contained true `
        --output $publishPath `
        --nologo

    Copy-AeroHubFrontend -FrontendRoot $frontendRoot -WebRoot (Join-Path $publishPath 'wwwroot')
    # The aircraft registry database and sample imports are looked up under fixtures/
    # relative to the executable, so they have to ship with the app.
    Copy-Item -Recurse -Force (Join-Path $repoRoot 'fixtures') (Join-Path $publishPath 'fixtures')

    if (-not $SkipInstallerCompiler) {
        $isccPath = (Get-Command iscc -ErrorAction SilentlyContinue).Source
        if (-not $isccPath) {
            $isccPath = @(
                (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
                (Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe')
            ) | Where-Object { Test-Path $_ } | Select-Object -First 1
        }
        if (-not $isccPath) {
            throw 'Inno Setup Compiler (iscc.exe) was not found. Install Inno Setup or rerun with -SkipInstallerCompiler.'
        }

        Invoke-Native $isccPath (Join-Path $repoRoot 'installer/AeroHub.iss')
    }

    Write-Host "Published application: $publishPath"
    if (-not $SkipInstallerCompiler) {
        Write-Host "Installer created in: $(Join-Path $outputPath 'setup')"
    }
}
finally {
    Pop-Location
}
