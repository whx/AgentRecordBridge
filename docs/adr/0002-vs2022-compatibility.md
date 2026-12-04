# ADR 0002 Visual Studio 2022 compatibility

Status: accepted, 2026-12-02, at the user's explicit request.

## Context

The original skeleton used .NET 10 and `.slnx`. The developer requires Visual
Studio 2022 and currently has version 17.10 with .NET SDK 8.0.302 installed.
.NET 10 targeting requires Visual Studio 2026 (18.0+), and VS2022 17.10 predates
the newer solution format's IDE support. A different solution extension alone
does not fix SDK and target-framework compatibility.

## Decision

- Target .NET 8 and C# 12; use the existing 8.0.302 SDK feature band with patch
  roll-forward, excluding previews. Record the SDK in `global.json`.
- Use a single classic `AgentRecordBridge.sln` for Visual Studio, scripts and CI.
- Use Avalonia 11.3.23 and its xUnit 2 headless integration, with Test SDK 17.10.
  Avalonia 12.2.1's analyzers require Roslyn 4.14; VS2022 17.10 runs Roslyn 4.10.
  Keep the nine-module architecture. Validate dependency compatibility
  with the actual VS2022 MSBuild and compiler, not only a newer CLI.
- Prefer a system SDK satisfying `global.json` in the Windows helper. Fall back to
  a project-local SDK only if it resolves successfully. Local SDK installation
  does not configure Visual Studio's SDK resolver.

## Consequences

This makes the IDE constraint explicit and supersedes ADR 0001's runtime choice.
.NET 8 reached end of support on 2026-11-10. This is a development compatibility
baseline, not a claim of a supported production runtime. Reassess the runtime and
SDK patch policy before public release; moving to a supported runtime may require
upgrading the IDE. No IDE upgrade or system SDK installation is performed by this
change. The repository's old local .NET 10 SDK can remain ignored and unused.

## References

- [Microsoft SDK/MSBuild/Visual Studio compatibility](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs)
- [Microsoft SLNX introduction](https://devblogs.microsoft.com/visualstudio/new-simpler-solution-file-format/)
- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
