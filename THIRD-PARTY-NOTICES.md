# Third-party dependency inventory

This is an initial inventory, not the final redistributable license notice bundle.
Review direct and transitive licenses before releasing packaged binaries.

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
