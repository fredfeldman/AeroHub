param(
    [string]$Configuration = 'Release',
    [string]$OutputRoot = 'release/aerohub-rc'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging-common.ps1')

$repoRoot = Split-Path -Parent $PSScriptRoot
$backendProject = Join-Path $repoRoot 'src/backend/AeroHub.Api/AeroHub.Api.csproj'
$frontendRoot = Join-Path $repoRoot 'src/frontend/AeroHub.Web'
$outputPath = Join-Path $repoRoot $OutputRoot
$backendPath = Join-Path $outputPath 'backend'

Push-Location $repoRoot
try {
    Build-AeroHubFrontend -FrontendRoot $frontendRoot

    if (Test-Path $outputPath) {
        Remove-Item -Recurse -Force $outputPath
    }
    New-Item -ItemType Directory -Force -Path $backendPath | Out-Null

    Write-Host 'Publishing backend...'
    Invoke-Native dotnet publish $backendProject --configuration $Configuration --output $backendPath --nologo

    Write-Host 'Packaging release bundle...'
    # The API serves the UI from wwwroot next to the executable (UseStaticFiles + MapFallbackToFile).
    Copy-AeroHubFrontend -FrontendRoot $frontendRoot -WebRoot (Join-Path $backendPath 'wwwroot')
    # Fixtures sit at the bundle root; the backend finds them by walking up from its own folder.
    Copy-Item -Recurse -Force (Join-Path $repoRoot 'fixtures') (Join-Path $outputPath 'fixtures')
    Copy-Item -Recurse -Force (Join-Path $repoRoot 'docs') (Join-Path $outputPath 'docs')
    Copy-Item -Force (Join-Path $repoRoot 'README.md') (Join-Path $outputPath 'README.md')

    Write-Host "Release bundle created at: $outputPath"
    Write-Host "Run it with: dotnet $(Join-Path $backendPath 'AeroHub.Api.dll')"
}
finally {
    Pop-Location
}
