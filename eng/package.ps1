param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    [xml]$properties = Get-Content Directory.Build.props -Raw
    $version = [string]$properties.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid release version.' }
    if (-not (Test-Path -LiteralPath "docs/releases/v$version.md")) { throw 'Release notes are missing.' }
    $runtime = 'win-x64'
    $name = "AgentRecordBridge-$version-$runtime"
    $stage = Join-Path $projectRoot "artifacts/staging/$name"
    $output = Join-Path $projectRoot 'artifacts/release'
    $archive = Join-Path $output "$name.zip"
    if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $archive)) {
        throw 'Packaging output already exists. Use a fresh checkout or move the previous artifacts first.'
    }
    New-Item -ItemType Directory -Path $stage, $output -Force | Out-Null
    dotnet publish src/AgentRecordBridge.Desktop/AgentRecordBridge.Desktop.csproj `
        --configuration Release --runtime $runtime --self-contained true `
        -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugSymbols=false -p:DebugType=None `
        -p:ContinuousIntegrationBuild=true --output $stage
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    foreach ($required in @('AgentRecordBridge.Desktop.exe', 'AgentRecordBridge.Desktop.dll',
        'AgentRecordBridge.Adapters.Codex.dll', 'AgentRecordBridge.Adapters.WorkBuddy.dll',
        'AgentRecordBridge.Adapters.Antigravity.dll', 'AgentRecordBridge.Adapters.Dsh.dll',
        'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'e_sqlite3.dll', 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $stage $required))) { throw "Missing runtime file: $required" }
    }
    $assemblyVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage 'AgentRecordBridge.Desktop.dll')).ProductVersion
    if (($assemblyVersion -split '\+')[0] -ne $version) { throw 'Published version does not match the release.' }
    Copy-Item -LiteralPath LICENSE, README.md, README.en.md, README.zh-CN.md, THIRD-PARTY-NOTICES.md -Destination $stage
    Copy-Item -LiteralPath docs -Destination $stage -Recurse
    Copy-Item -LiteralPath eng/portable-readme.txt -Destination (Join-Path $stage 'README.txt')
    $licenses = Join-Path $stage 'licenses'
    New-Item -ItemType Directory -Path $licenses | Out-Null
    Copy-Item -LiteralPath (Join-Path $projectRoot 'licenses') -Destination (Join-Path $licenses 'upstream') -Recurse

    $assets = Get-Content src/AgentRecordBridge.Desktop/obj/project.assets.json -Raw | ConvertFrom-Json
    $packageRoots = @($assets.packageFolders.PSObject.Properties.Name)
    $inventory = @()
    foreach ($entry in $assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' }) {
        $directory = $null
        foreach ($root in $packageRoots) {
            $candidate = Join-Path $root $entry.Value.path
            if (Test-Path -LiteralPath $candidate) { $directory = $candidate; break }
        }
        if (-not $directory) { throw "Restored package is missing: $($entry.Name)" }
        [xml]$nuspec = Get-Content -LiteralPath (Get-ChildItem -LiteralPath $directory -Filter '*.nuspec' | Select-Object -First 1).FullName -Raw
        $metadata = $nuspec.package.metadata
        $packageId = [string]$metadata.id
        $packageVersion = [string]$metadata.version
        $destination = Join-Path $licenses "packages/$packageId/$packageVersion"
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        $notices = @(Get-ChildItem -LiteralPath $directory -Recurse -File | Where-Object {
            $_.Name -match '^(licen[cs]e|notice|copying|copyright|third.?party.?notices?)(\..*)?$'
        })
        foreach ($notice in $notices) {
            $relative = [IO.Path]::GetRelativePath($directory, $notice.FullName)
            $target = Join-Path $destination $relative
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            Copy-Item -LiteralPath $notice.FullName -Destination $target
        }
        $fallback = switch -Wildcard ($packageId) {
            'Avalonia.BuildServices' { 'Avalonia.BuildServices.LICENSE.txt'; break }
            'Avalonia*' { 'Avalonia.LICENSE.md'; break }
            'MicroCom.Runtime' { 'MicroCom.LICENSE.txt'; break }
            'Microsoft.Data.Sqlite*' { 'EFCore.LICENSE.txt'; break }
            'Microsoft.Extensions.*' { 'DotNet.LICENSE.txt'; break }
            'SQLitePCLRaw.*' { 'SQLitePCLRaw.LICENSE.txt'; break }
            'Tmds.DBus.*' { 'Tmds.DBus.LICENSE.txt'; break }
            'ZstdSharp.Port' { 'ZstdSharp.LICENSE.txt'; break }
            default { $null }
        }
        if ($fallback) {
            Copy-Item -LiteralPath (Join-Path $projectRoot "licenses/$fallback") -Destination $destination
        } elseif (-not ($notices | Where-Object { $_.Name -match '^(licen[cs]e|copying)(\..*)?$' })) {
            throw "Review the redistributable license for $packageId before releasing."
        }
        $inventory += [ordered]@{
            id = $packageId; version = $packageVersion; license = $metadata.license.InnerText
            repository = $metadata.repository.url; sourceCommit = $metadata.repository.commit
        }
    }

    $runtimeConfig = Get-Content -LiteralPath (Join-Path $stage 'AgentRecordBridge.Desktop.runtimeconfig.json') -Raw | ConvertFrom-Json
    $runtimeVersion = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
    if (-not $runtimeVersion) { throw 'The application is not self-contained.' }
    $runtimePack = $null
    $packRoots = @($packageRoots) + @((Join-Path (Split-Path -Parent (Get-Command dotnet).Source) 'packs'))
    foreach ($root in $packRoots) {
        $candidate = Join-Path $root "Microsoft.NETCore.App.Runtime.win-x64/$runtimeVersion"
        if (Test-Path -LiteralPath $candidate) { $runtimePack = $candidate; break }
    }
    if (-not $runtimePack) { throw 'The .NET runtime license directory was not found.' }
    $runtimeLicenses = Join-Path $licenses 'dotnet-runtime'
    New-Item -ItemType Directory -Path $runtimeLicenses | Out-Null
    $runtimeNotices = @(Get-ChildItem -LiteralPath $runtimePack -File | Where-Object { $_.Name -match 'license|notice' })
    if ($runtimeNotices.Count -lt 2) { throw 'The .NET runtime license or third-party notices are missing.' }
    $runtimeNotices | Copy-Item -Destination $runtimeLicenses
    $inventory | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $licenses 'packages.json') -Encoding utf8

    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the source commit.' }
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the build SDK.' }
    [ordered]@{
        application = 'AgentRecordBridge'; version = $version; sourceCommit = $commit
        runtimeIdentifier = $runtime; runtimeVersion = $runtimeVersion; sdkVersion = $sdk
        selfContained = $true; builtAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'build-info.json') -Encoding utf8

    # Start only this packaged process, with synthetic empty agent homes.
    $smokeRoot = Join-Path $projectRoot ('artifacts/smoke/' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $smokeRoot | Out-Null
    $previousEnvironment = @{}
    $smokeProcess = $null
    try {
        foreach ($variable in @('CODEX_HOME', 'WORKBUDDY_CONFIG_DIR', 'CODEBUDDY_CONFIG_DIR', 'ANTIGRAVITY_DATA_DIR', 'DSH_HOME')) {
            $previousEnvironment[$variable] = [Environment]::GetEnvironmentVariable($variable, 'Process')
            [Environment]::SetEnvironmentVariable($variable, (Join-Path $smokeRoot $variable), 'Process')
        }
        $smokeProcess = Start-Process -FilePath (Join-Path $stage 'AgentRecordBridge.Desktop.exe') `
            -WorkingDirectory $stage -WindowStyle Hidden -PassThru
        if ($smokeProcess.WaitForExit(5000)) { throw "Packaged application exited during startup: $($smokeProcess.ExitCode)" }
    } finally {
        if ($smokeProcess) {
            if (-not $smokeProcess.HasExited) { $smokeProcess.Kill($true); $smokeProcess.WaitForExit() }
            $smokeProcess.Dispose()
        }
        foreach ($variable in $previousEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($variable, $previousEnvironment[$variable], 'Process')
        }
    }

    Compress-Archive -LiteralPath $stage -DestinationPath $archive -CompressionLevel Optimal
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name.zip" | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
    if ($env:GITHUB_OUTPUT) { "version=$version" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 }
    Write-Host "Packaged $name.zip ($((Get-Item -LiteralPath $archive).Length) bytes)."
} finally {
    Pop-Location
}
