# Contributing

Start with README, the architecture rules and the compatibility matrix. Keep PRs
focused on one behavior or adapter capability. Add an ADR for a dependency-boundary,
wire-format or public-contract change.

## Local checks

```sh
dotnet test AgentRecordBridge.sln --configuration Release
```

On Windows with the local SDK, use `pwsh -File eng/build.ps1 -Task Test -Configuration Release`.

Include meaningful regression tests for storage/identity/path changes. Use temporary
directories and synthetic records. Never require a real API key, live conversation
or writable agent installation for the default test suite.

The transfer layer rejects symbolic links in local paths, including temporary
directories. CI sets `TMPDIR` to the runner-owned directory because macOS's default
temporary path traverses the `/var` symbolic link. For local macOS tests, set
`TMPDIR` to an existing physical directory without symlink ancestors.

New adapter contributions follow `docs/adapters/README.md`. Distinguish supported
versions from planned ones, and archive completeness from native resume support.

Do not commit SDKs, build output, personal paths in fixtures, tokens or real company
data. New dependencies need a purpose and a version in Directory.Packages.props.
The project is licensed under the [MIT License](LICENSE).
