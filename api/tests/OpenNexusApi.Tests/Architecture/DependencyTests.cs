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
                var ownDomain = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, "Domain"));
                var publicContracts = Path.GetFullPath(Path.Combine(directory.FullName, "src/Modules")) + Path.DirectorySeparatorChar;
                Assert.All(references, reference => Assert.True(
                    reference.Contains($"{Path.DirectorySeparatorChar}Platform{Path.DirectorySeparatorChar}") ||
                    reference.StartsWith(ownDomain + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    reference.StartsWith(publicContracts, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(Path.GetDirectoryName(reference)) == "PublicContracts" && reference.EndsWith(".Contracts.csproj", StringComparison.Ordinal),
                    $"Module reference must target Platform, its own Domain or a public contract assembly: {project} -> {reference}"));
            }
        }
    }

    [Fact]
    public void Domain_assemblies_depend_only_on_BCL_and_the_shared_domain_kernel()
    {
        var assemblies = new[] { typeof(OpenNexus.Modules.Directory.Domain.Tenant).Assembly,
            typeof(OpenNexus.Modules.Customers.Domain.Customer).Assembly, typeof(OpenNexus.Modules.Metadata.Domain.CustomFieldDefinition).Assembly,
            typeof(OpenNexus.Modules.Contacts.Domain.Contact).Assembly, typeof(OpenNexus.Modules.Activities.Domain.Activity).Assembly,
            typeof(OpenNexus.Modules.Sales.Domain.Pipeline).Assembly, typeof(OpenNexus.Modules.Integrations.Domain.WebhookSubscription).Assembly, typeof(OpenNexus.Platform.Domain.Entity).Assembly };
        foreach (var assembly in assemblies)
            Assert.All(assembly.GetReferencedAssemblies(), reference => Assert.True(
                reference.Name!.StartsWith("System", StringComparison.Ordinal) || reference.Name is "netstandard" or "OpenNexus.Platform.Domain",
                $"Domain dependency is not allowed: {assembly.GetName().Name} -> {reference.Name}"));
    }

    [Fact]
    public void Public_contract_projects_and_assemblies_do_not_import_module_implementations_or_domains()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "OpenNexusApi.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var project in Directory.EnumerateFiles(Path.Combine(root.FullName, "src/Modules"), "*.Contracts.csproj", SearchOption.AllDirectories))
        {
            Assert.Equal("PublicContracts", Path.GetFileName(Path.GetDirectoryName(project)));
            var document = XDocument.Load(project);
            Assert.Empty(document.Descendants("PackageReference"));
            Assert.Empty(document.Descendants("FrameworkReference"));
            Assert.Empty(document.Descendants("ProjectReference"));
        }
        foreach (var assembly in new[] { typeof(OpenNexus.Modules.Customers.PublicContracts.ICustomerLookup).Assembly,
            typeof(OpenNexus.Modules.Contacts.PublicContracts.IContactLookup).Assembly })
            Assert.All(assembly.GetReferencedAssemblies(), reference => Assert.True(
                reference.Name!.StartsWith("System", StringComparison.Ordinal) || reference.Name == "netstandard",
                $"Public contracts must not import implementation/domain types: {reference.Name}"));
    }

    [Fact]
    public void Domain_projects_cannot_declare_framework_packages_or_other_platform_dependencies()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "OpenNexusApi.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var kernel = Path.GetFullPath(Path.Combine(root.FullName, "src/Platform/OpenNexus.Platform.Domain/OpenNexus.Platform.Domain.csproj"));
        foreach (var project in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.Domain.csproj", SearchOption.AllDirectories))
        {
            var document = XDocument.Load(project);
            Assert.Empty(document.Descendants("PackageReference"));
            Assert.Empty(document.Descendants("FrameworkReference"));
            foreach (var reference in document.Descendants("ProjectReference"))
            {
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, reference.Attribute("Include")!.Value));
                Assert.Equal(kernel, target, ignoreCase: true);
            }
        }
    }
}
