using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;

namespace OpenNexusApi.Tests.Architecture;

public sealed class ModuleTemplateTests
{
    [Fact]
    public async Task Local_template_builds_an_isolated_module_with_a_kernel_only_domain()
    {
        var api = new DirectoryInfo(AppContext.BaseDirectory);
        while (api != null && !File.Exists(Path.Combine(api.FullName, "OpenNexusApi.slnx"))) api = api.Parent;
        Assert.NotNull(api);
        var root = Directory.CreateTempSubdirectory("opennexus-template-").FullName;
        try
        {
            // Mirror only build settings and the required Platform projects. Never reference the host.
            foreach (var file in new[] { "global.json", "Directory.Build.props", "Directory.Packages.props" })
                File.Copy(Path.Combine(api.FullName, file), Path.Combine(root, file));
            foreach (var project in new[] { "OpenNexus.Platform.Core", "OpenNexus.Platform.Domain", "OpenNexus.Platform.Application" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(api.FullName, "src", "Platform", project), "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(api.FullName, file);
                if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
                var target = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            await Dotnet(root, "new", "install", Path.Combine(api.FullName, "templates", "crm-module"));
            var invalid = Directory.CreateDirectory(Path.Combine(root, "invalid")).FullName;
            foreach (var name in new[] { "9Invalid", "Bad.Name", "bad-name", "NUL", "CUSTOMERS", new string('A', 49) })
            {
                await Dotnet(root, "new", "crm-module", "-n", name, "-o", invalid);
                Assert.Empty(Directory.EnumerateFileSystemEntries(invalid));
            }

            var module = Path.Combine(root, "src", "Modules", "StockItems2");
            await Dotnet(root, "new", "crm-module", "-n", "StockItems2", "-o", module);
            const string assembly = "OpenNexus.Modules.StockItems2";
            var projectFile = Path.Combine(module, assembly + ".csproj");
            var domain = XDocument.Load(Path.Combine(module, "Domain", assembly + ".Domain.csproj"));
            Assert.Equal("../../../Platform/OpenNexus.Platform.Domain/OpenNexus.Platform.Domain.csproj",
                Assert.Single(domain.Descendants("ProjectReference")).Attribute("Include")?.Value);
            Assert.Empty(domain.Descendants("PackageReference"));
            Assert.Empty(domain.Descendants("FrameworkReference"));
            Assert.Equal("Domain/**/*.cs", Assert.Single(XDocument.Load(projectFile).Descendants("Compile")).Attribute("Remove")?.Value);
            await Dotnet(root, "build", projectFile, "-c", "Release", "--disable-build-servers");
            var dll = Path.Combine(module, "bin", "Release", "net10.0", assembly + ".dll");
            var type = Assert.Single(Assembly.Load(await File.ReadAllBytesAsync(dll)).GetExportedTypes());
            Assert.Equal(assembly + ".StockItems2Module", type.FullName);
            Assert.Equal("stockitems2", Assert.IsAssignableFrom<IModule>(Activator.CreateInstance(type)).Id);

            await VerifyFeatures(api.FullName, root, module, projectFile, dll);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task VerifyFeatures(string api, string root, string module, string projectFile, string dll)
    {
        await Dotnet(root, "new", "install", Path.Combine(api, "templates", "crm-read"),
            Path.Combine(api, "templates", "crm-command"));
        await Dotnet(root, "reference", "add", "src/Platform/OpenNexus.Platform.Application/OpenNexus.Platform.Application.csproj",
            "--project", projectFile);

        await GenerateFeature(root, module, "crm-read", "GetStockSummary", "Query");
        await GenerateFeature(root, module, "crm-read", "GetStockDetails", "Query", "--guarded");
        await GenerateFeature(root, module, "crm-command", "AdjustStock", "Command");

        // Running the probe builds the generated project through its project reference.
        // Keep the probe host and Wolverine discovery out of the API test process.
        var probe = Directory.CreateDirectory(Path.Combine(root, "ReadProbe")).FullName;
        foreach (var file in new[] { "ReadProbe.csproj", "Program.cs" })
            File.Copy(Path.Combine(api, "tests", "OpenNexusApi.Tests", "Architecture", "ReadProbe", file + ".txt"),
                Path.Combine(probe, file));
        await Dotnet(root, "run", "--project", probe, "-c", "Release", "--disable-build-servers");

        var sample = Assembly.Load(await File.ReadAllBytesAsync(dll));
        const string prefix = "OpenNexus.Modules.StockItems2.Features.GetStockSummary.GetStockSummary";
        var query = sample.GetType(prefix + "Query", throwOnError: true)!;
        var response = sample.GetType(prefix + "Response", throwOnError: true)!;
        var handler = sample.GetType(prefix + "Handler", throwOnError: true)!;
        Assert.Equal(typeof(MembershipRequest<>).MakeGenericType(response), query.BaseType);
        var request = Assert.IsAssignableFrom<IApplicationRequest>(Activator.CreateInstance(query));
        Assert.Equal(new RequestAccess(true), request.Access);
        var handle = handler.GetMethod("Handle", [query, typeof(CancellationToken)]);
        Assert.NotNull(handle);
        Assert.Equal(typeof(ValueTask<>).MakeGenericType(response), handle.ReturnType);
        var error = Assert.Throws<TargetInvocationException>(() =>
            handle.Invoke(Activator.CreateInstance(handler), [request, CancellationToken.None]));
        Assert.IsType<RequestAccessDeniedException>(error.InnerException);
    }

    private static async Task GenerateFeature(string root, string module, string template, string name, string suffix, params string[] options)
    {
        var source = Path.Combine(root, "src");
        var output = Path.Combine(module, "Features", name);
        var before = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        foreach (var invalid in new[] { "9Invalid", "Bad.Name", "bad-name", "NUL", "CUSTOMERS", new string('A', 49) })
        {
            await Dotnet(root, ["new", template, "--module", "StockItems2", "-n", invalid, "-o", output, .. options]);
            await Dotnet(root, ["new", template, "--module", invalid, "-n", name, "-o", output, .. options]);
            Assert.False(Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any());
        }

        await Dotnet(root, ["new", template, "--module", "StockItems2", "-n", name, "-o", output, .. options]);
        var added = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Except(before.Keys);
        Assert.Equal(Path.Combine(output, name + suffix + ".cs"), Assert.Single(added));
        foreach (var (path, bytes) in before)
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    private static async Task Dotnet(string root, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in new[] { "DOTNET_CLI_HOME", "HOME", "USERPROFILE" }) start.Environment[key] = root;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["NUGET_PACKAGES"] = Path.Combine(root, "packages");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
