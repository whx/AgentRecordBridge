param(
    [ValidateSet('Restore', 'Build', 'Test', 'Run')]
    [string] $Task = 'Test',
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localSdk = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
Push-Location $projectRoot
try {
    $dotnetCommand = $null
    $systemDotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    $candidates = @()
    if ($systemDotnet) { $candidates += $systemDotnet.Source }
    if (Test-Path -LiteralPath $localSdk) { $candidates += $localSdk }
    foreach ($candidate in $candidates) {
        # Let global.json resolve a compatible SDK before selecting a host.
        & $candidate --version 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) {
            $dotnetCommand = $candidate
            break
        }
    }
    if (-not $dotnetCommand) {
        throw 'The SDK selected by global.json is missing. Install it or run eng/bootstrap.ps1.'
    }
    switch ($Task) {
        'Restore' { & $dotnetCommand restore AgentRecordBridge.sln }
        'Build' { & $dotnetCommand build AgentRecordBridge.sln --configuration $Configuration }
        'Test' { & $dotnetCommand test AgentRecordBridge.sln --configuration $Configuration }
        'Run' { & $dotnetCommand run --project src/AgentRecordBridge.Desktop --configuration $Configuration }
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet $Task failed with exit code $LASTEXITCODE." }
} finally {
    Pop-Location
}
