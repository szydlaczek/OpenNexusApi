using System.Xml.Linq;

namespace OpenNexusApi.Tests.Architecture;

public sealed class DependencyTests
{
    [Fact]
    public void Platform_must_not_reference_host_or_business_modules_and_modules_must_not_reference_each_other()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenNexusApi.slnx")))
        {
            directory = directory.Parent;
        }
        Assert.NotNull(directory);

        foreach (var project in Directory.EnumerateFiles(Path.Combine(directory.FullName, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var references = XDocument.Load(project).Descendants("ProjectReference")
                .Select(reference => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, reference.Attribute("Include")!.Value)));
            if (project.Contains($"{Path.DirectorySeparatorChar}Platform{Path.DirectorySeparatorChar}"))
            {
                Assert.All(references, reference => Assert.Contains($"{Path.DirectorySeparatorChar}Platform{Path.DirectorySeparatorChar}", reference));
            }
            if (project.Contains($"{Path.DirectorySeparatorChar}Modules{Path.DirectorySeparatorChar}"))
            {
                Assert.All(references, reference => Assert.Contains($"{Path.DirectorySeparatorChar}Platform{Path.DirectorySeparatorChar}", reference));
            }
        }
    }
}
