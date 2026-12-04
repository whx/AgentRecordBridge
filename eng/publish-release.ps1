param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')][string]$Repository,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Commit
)

$ErrorActionPreference = 'Stop'
if (-not $env:GH_TOKEN) { throw 'A GitHub Actions token is required.' }
$projectRoot = Split-Path -Parent $PSScriptRoot
$tag = "v$Version"
$output = Join-Path $projectRoot 'artifacts/release'
$archiveName = "AgentRecordBridge-$Version-win-x64.zip"
$archive = Join-Path $output $archiveName
$checksums = Join-Path $output 'SHA256SUMS.txt'
$notes = Join-Path $projectRoot "docs/releases/$tag.md"
foreach ($file in @($archive, $checksums, $notes)) {
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing release input: $file" }
}
$expected = (Get-Content -LiteralPath $checksums -Raw).Trim()
$actual = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($expected -cne "$actual  $archiveName") { throw 'Release archive checksum mismatch.' }
$headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json' }
function Get-OptionalResource([string]$Path) {
    try { Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/$Path" -Headers $headers }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { return $null }
        throw
    }
}
$release = Get-OptionalResource "releases/tags/$tag"
if ($release -and -not $release.draft) {
    Write-Host "$tag is already published; existing assets will not be replaced."
    exit 0
}
if ($release -and $release.target_commitish -ne $Commit) { throw 'An existing draft targets a different commit.' }
$reference = Get-OptionalResource "git/ref/tags/$tag"
if ($reference -and ($reference.object.type -ne 'commit' -or $reference.object.sha -ne $Commit)) {
    throw 'An existing tag does not point directly to this release commit.'
}
if (-not $release) {
    gh release create $tag --repo $Repository --target $Commit --title "$tag - Windows x64 preview" `
        --notes-file $notes --draft --prerelease --latest=false
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the release draft.' }
}
gh release upload $tag $archive $checksums --repo $Repository --clobber
if ($LASTEXITCODE -ne 0) { throw 'Uploading release files failed; the release remains a draft.' }
$verifyDirectory = Join-Path $projectRoot ('artifacts/verify/' + [Guid]::NewGuid().ToString('N'))
gh release download $tag --repo $Repository --dir $verifyDirectory --pattern $archiveName --pattern SHA256SUMS.txt
if ($LASTEXITCODE -ne 0) { throw 'Could not download the draft assets for verification.' }
foreach ($file in @($archiveName, 'SHA256SUMS.txt')) {
    $localHash = (Get-FileHash -LiteralPath (Join-Path $output $file) -Algorithm SHA256).Hash
    $remoteHash = (Get-FileHash -LiteralPath (Join-Path $verifyDirectory $file) -Algorithm SHA256).Hash
    if ($localHash -ne $remoteHash) { throw "Uploaded asset verification failed: $file" }
}
gh release edit $tag --repo $Repository --draft=false --prerelease --latest=false
if ($LASTEXITCODE -ne 0) { throw 'Publishing the verified release failed.' }
Write-Host "Published https://github.com/$Repository/releases/tag/$tag"
