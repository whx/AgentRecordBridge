# Third-party dependency inventory

This is the source dependency inventory. Binary packages also contain a `licenses/`
directory with notices from the restored NuGet packages and .NET runtime pack,
upstream license snapshots, and an exact dependency inventory. Snapshot sources
are recorded in [licenses/sources.json](licenses/sources.json).

| Dependency | Upstream |
| --- | --- |
| .NET | https://github.com/dotnet |
| Avalonia and Fluent theme | https://github.com/AvaloniaUI/Avalonia |
| CommunityToolkit.Mvvm | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Extensions.DependencyInjection | https://github.com/dotnet/runtime |
| ZstdSharp.Port (managed C# Zstandard decoder) | https://github.com/oleg-st/ZstdSharp |
| Microsoft.Data.Sqlite (C# provider) | https://github.com/dotnet/efcore |
| SQLitePCLRaw and bundled native SQLite | https://github.com/ericsink/SQLitePCL.raw / https://sqlite.org |
| Microsoft.NET.Test.Sdk | https://github.com/microsoft/vstest |
| xUnit and its VS runner | https://github.com/xunit |

Exact direct versions are in Directory.Packages.props. txcript is a design reference,
not a runtime dependency; this project does not copy its implementation.
