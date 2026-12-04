using System.Xml.Linq;

namespace AgentRecordBridge.Tests.Architecture;

public sealed class DependencyRulesTests
{
    private static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        ["Domain"] = [],
        ["Abstractions"] = ["Domain"],
        ["Application"] = ["Domain", "Abstractions", "Packaging"],
        ["Packaging"] = ["Domain", "Abstractions"],
        ["Infrastructure"] = ["Domain", "Abstractions"],
        ["AdapterSupport"] = ["Domain"],
        ["Adapters.Codex"] = ["Domain", "Abstractions", "AdapterSupport"],
        ["Adapters.WorkBuddy"] = ["Domain", "Abstractions", "AdapterSupport"],
        ["Adapters.Antigravity"] = ["Domain", "Abstractions", "AdapterSupport"],
        ["Adapters.Dsh"] = ["Domain", "Abstractions", "AdapterSupport"],
        ["Desktop"] = ["Domain", "Abstractions", "Application", "Packaging", "Infrastructure",
            "Adapters.Codex", "Adapters.WorkBuddy", "Adapters.Antigravity", "Adapters.Dsh"],
    };

    [Fact]
    public void Production_projects_follow_dependency_rules()
    {
        var projects = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.Equal(AllowedReferences.Count, projects.Length);

        foreach (var path in projects)
        {
            var name = ShortName(path);
            Assert.True(AllowedReferences.ContainsKey(name), $"Document dependency rules for new project {name}.");
            var document = XDocument.Load(path);
            foreach (var reference in document.Descendants("ProjectReference"))
            {
                var dependency = ShortName(reference.Attribute("Include")!.Value);
                Assert.True(AllowedReferences[name].Contains(dependency), $"Forbidden dependency: {name} -> {dependency}");
            }

            if (name != "Desktop")
            {
                Assert.DoesNotContain(document.Descendants("PackageReference"), element =>
                    (element.Attribute("Include")?.Value ?? "").StartsWith("Avalonia", StringComparison.Ordinal));
            }

            if (name == "Domain")
            {
                Assert.Empty(document.Descendants("PackageReference"));
            }
        }
    }

    [Fact]
    public void Desktop_features_do_not_reference_concrete_adapters_or_infrastructure()
    {
        var directory = Path.Combine(RepositoryRoot(), "src", "AgentRecordBridge.Desktop", "Features");
        foreach (var path in Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(path);
            Assert.DoesNotContain("AgentRecordBridge.Adapters.", source);
            Assert.DoesNotContain("AgentRecordBridge.Infrastructure", source);
            Assert.DoesNotContain("AgentRecordBridge.AdapterSupport", source);
        }
    }

    private static string ShortName(string path) =>
        Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).Replace("AgentRecordBridge.", "", StringComparison.Ordinal);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AgentRecordBridge.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Run architecture tests from a source checkout.");
    }
}
