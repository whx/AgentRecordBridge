param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$settings = Get-Content -LiteralPath (Join-Path $projectRoot 'global.json') -Raw | ConvertFrom-Json
$installRoot = Join-Path $projectRoot '.tools/dotnet'
$installerPath = Join-Path $projectRoot '.tools/dotnet-install.ps1'
New-Item -ItemType Directory -Path (Split-Path -Parent $installerPath) -Force | Out-Null
Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installerPath
& $installerPath -Version $settings.sdk.version -Architecture x64 -InstallDir $installRoot -NoPath
$executable = Join-Path $installRoot 'dotnet.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Local .NET SDK installation did not produce dotnet.exe.' }
& $executable --version
if ($LASTEXITCODE -ne 0) { throw 'Local .NET SDK verification failed.' }
