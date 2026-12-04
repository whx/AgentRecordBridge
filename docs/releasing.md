# Releases

Application versions are defined in `Directory.Build.props`; `.agentpack` format
versions remain independent. The first binary release is `v0.1.0`, marked as a
GitHub prerelease. Use patch versions for fixes and minor versions for new features
while the application is experimental. Do not label an unverified migration as stable.

## Cloud builds

The **Windows release** workflow runs when `Directory.Build.props` changes on
`main`, or from **Actions → Windows release → Run workflow** on `main`.
For a new version, update the version and add `docs/releases/vVERSION.md` in the
same commit. Changes to unrelated source files run normal CI without publishing.

The workflow tests the solution and publishes a self-contained Windows x64 app.
It validates required runtime/native files and the product version, collects
dependency and runtime notices, starts the packaged app against isolated empty
agent homes, then creates a ZIP and SHA256 checksum file. Build files are retained
as a workflow artifact for 14 days.

Only the subsequent publishing job has `contents: write`. It creates a draft at
the exact build commit, uploads the files, downloads them to check their hashes,
then publishes a prerelease. It never replaces assets in an already published
release. A rerun can finish an incomplete draft targeting the same commit.
A draft or tag for a different commit fails explicitly. No personal access token
or local credentials are required; the job uses GitHub's temporary workflow token.

All releases from this workflow remain prereleases until a separate stable-release
decision updates the workflow. Windows 11 x64 is the initial desktop target.
Three-platform source CI is not certification of native agents on macOS or Linux.

## Packaging from a checkout

On Windows with PowerShell 7 and the SDK selected by `global.json`:

```powershell
dotnet test AgentRecordBridge.sln --configuration Release
pwsh -File eng/package.ps1
```

Use a fresh checkout or move previous `artifacts/staging` and `artifacts/release`
output before packaging again. The script does not delete or overwrite an earlier
package. The application is not trimmed or single-file bundled, so native graphics
and SQLite dependencies stay alongside the executable. Keep the full ZIP contents.

NuGet dependency versions and sources are recorded in `licenses/packages.json` in
the package. License files from the restored packages are copied verbatim alongside
upstream snapshots under `licenses/upstream`; their provenance is in `sources.json`.
The runtime pack's own license and notices are also included. Review snapshots when
updating dependencies. `build-info.json` records source commit, SDK and runtime versions.
