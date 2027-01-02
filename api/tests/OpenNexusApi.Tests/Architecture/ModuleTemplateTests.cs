using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;
using OpenNexus.Platform.Core.Security;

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
            foreach (var project in new[] { "OpenNexus.Platform.Core", "OpenNexus.Platform.Domain", "OpenNexus.Platform.Application",
                         "OpenNexus.Platform.Persistence" })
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
            Path.Combine(api, "templates", "crm-command"), Path.Combine(api, "templates", "crm-metadata"),
            Path.Combine(api, "templates", "crm-read-test"), Path.Combine(api, "templates", "crm-command-test"),
            Path.Combine(api, "templates", "crm-dbcontext"), Path.Combine(api, "templates", "crm-dbcontext-registration"),
            Path.Combine(api, "templates", "crm-dbcontext-healthcheck"), Path.Combine(api, "templates", "crm-tenant-entity"));
        await Dotnet(root, "reference", "add", "src/Platform/OpenNexus.Platform.Application/OpenNexus.Platform.Application.csproj",
            "src/Platform/OpenNexus.Platform.Persistence/OpenNexus.Platform.Persistence.csproj", "--project", projectFile);
        await GenerateContext(root, module);

        await GenerateItems(root, module, "crm-read", ["GetStockSummary"], "Query");
        await GenerateItems(root, module, "crm-read", ["GetStockDetails", "ListStockBins"], "Query", "--guarded");
        await GenerateItems(root, module, "crm-command", ["AdjustStock"], "Command");
        await GenerateItems(root, module, "crm-command", ["RecordStock"], "Command", "--guarded");

        await GenerateItems(root, module, "crm-metadata", ["StockItem", "StockBin"], "Metadata");

        var archive = Path.Combine(root, "src", "Modules", "StockArchive");
        await Dotnet(root, "new", "crm-module", "-n", "StockArchive", "-o", archive);
        await Dotnet(root, "reference", "add", "src/Platform/OpenNexus.Platform.Application/OpenNexus.Platform.Application.csproj",
            "--project", Path.Combine(archive, "OpenNexus.Modules.StockArchive.csproj"));
        await Dotnet(root, "new", "crm-read", "--module", "StockArchive", "-n", "GetStockDetails", "--guarded",
            "-o", Path.Combine(archive, "Features", "GetStockDetails"));
        await Dotnet(root, "new", "crm-metadata", "--module", "StockArchive", "-n", "StockItem",
            "-o", Path.Combine(archive, "Metadata", "StockItem"));

        // Running the probe builds both generated projects through their project references.
        // Keep the probe host and Wolverine discovery out of the API test process.
        var probe = Directory.CreateDirectory(Path.Combine(root, "ReadProbe")).FullName;
        foreach (var file in new[] { "ReadProbe.csproj", "Program.cs" })
            File.Copy(Path.Combine(api, "tests", "OpenNexusApi.Tests", "Architecture", "ReadProbe", file + ".txt"),
                Path.Combine(probe, file));
        await Dotnet(root, "run", "--project", probe, "-c", "Release", "--disable-build-servers");

        var sample = Assembly.Load(await File.ReadAllBytesAsync(dll));
        var summary = VerifyQuery(sample, "GetStockSummary", typeof(MembershipRequest<>));
        Assert.Equal(new RequestAccess(true), summary.Request.Access);
        var error = Assert.Throws<TargetInvocationException>(() =>
            summary.Handle.Invoke(Activator.CreateInstance(summary.Handle.DeclaringType!), [summary.Request, CancellationToken.None]));
        Assert.IsType<RequestAccessDeniedException>(error.InnerException);

        var details = VerifyGuardedQuery(sample, "GetStockDetails", "stockitems2.getstockdetails");
        var bins = VerifyGuardedQuery(sample, "ListStockBins", "stockitems2.liststockbins");
        var catalog = new PermissionCatalog([details, bins]);
        Assert.Equal(new[] { details.Name, bins.Name }, catalog.All);
        Assert.Empty(catalog.ApiKeyPermissions);

        await VerifyDenialTests(api, root, projectFile);
    }

    private static async Task GenerateTenantEntity(string root, string module)
    {
        var output = Path.Combine(module, "Domain");
        var before = Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        string[] args = ["new", "crm-tenant-entity", "-o", output];
        await RunDotnet(root, 102, [.. args, "--module", "StockLedger"]);
        await RunDotnet(root, 102, [.. args, "--entity", "StockItem"]);
        foreach (var invalid in new[] { "Bad.Name", "Customers", "Messaging", "Public", "NUL", new string('A', 49) })
            await Dotnet(root, [.. args, "--module", invalid, "--entity", "StockItem"]);
        foreach (var invalid in new[] { "9Bad", "Bad.Name", "CON", "Contacts", "Domain", "TenantEntity", "IAggregateRoot",
            "Create", "Version", "Guid", "Id", "TenantId", "CreatedAt", "UpdatedAt", new string('A', 49) })
            await Dotnet(root, [.. args, "--module", "StockLedger", "--entity", invalid]);
        Assert.Empty(Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories).Except(before.Keys));

        string[] generate = [.. args, "--module", "StockLedger", "--entity", "StockItem"];
        await Dotnet(root, generate);
        var file = Assert.Single(Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories).Except(before.Keys));
        Assert.Equal(Path.Combine(output, "StockItem.cs"), file);
        before.Add(file, await File.ReadAllBytesAsync(file));
        await RunDotnet(root, 73, generate);
        foreach (var (path, contents) in before)
            Assert.Equal(contents, await File.ReadAllBytesAsync(path));
    }

    private static async Task GenerateContext(string root, string module)
    {
        var output = Path.Combine(module, "Persistence");
        const string template = "crm-dbcontext";
        const string registration = "crm-dbcontext-registration";
        const string health = "crm-dbcontext-healthcheck";
        foreach (var item in new[] { template, registration, health })
        {
            await RunDotnet(root, 102, "new", item, "-o", output);
            foreach (var invalid in new[] { "9Bad", "Bad.Name", "NUL", "Customers", "Audit", "MESSAGING", "Wolverine", "Public", new string('A', 49) })
                await Dotnet(root, "new", item, "--module", invalid, "-o", output);
            Assert.False(Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any());
        }

        string[] generate = ["new", template, "--module", "StockItems2", "-o", output];
        await Dotnet(root, generate);
        var file = Assert.Single(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(output, "StockItems2DbContext.cs"), file);
        var original = await File.ReadAllBytesAsync(file);
        await RunDotnet(root, 73, generate);
        Assert.Equal(original, await File.ReadAllBytesAsync(file));

        // A second namespace keeps the empty-context checks intact in the same build.
        var mapped = Path.Combine(output, "Mapped");
        string[] args = ["new", template, "--module", "StockLedger", "-o", mapped];
        await Dotnet(root, [.. args, "--entity", "StockItem"]);
        await Dotnet(root, [.. args, "--table", "stock_items"]);
        foreach (var (entity, table) in new[] { ("Bad.Name", "stock_items"), ("NUL", "stock_items"),
            ("StockItem", "other.table"), ("StockItem", "outbox"), ("StockItem", new string('a', 41)) })
            await Dotnet(root, [.. args, "--entity", entity, "--table", table]);
        Assert.False(Directory.Exists(mapped) && Directory.EnumerateFileSystemEntries(mapped).Any());

        await GenerateTenantEntity(root, module);
        string[] mapping = [.. args, "--entity", "StockItem", "--table", "stock_items"];
        await Dotnet(root, mapping);
        var context = Assert.Single(Directory.EnumerateFiles(mapped, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(mapped, "StockLedgerDbContext.cs"), context);
        var bytes = await File.ReadAllBytesAsync(context);
        await RunDotnet(root, 73, [.. args, "--entity", "StockItem", "--table", "other_items"]);

        var before = Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        foreach (var (item, name) in new[] { (registration, "StockLedgerPersistenceExtensions.cs"),
            (health, "StockLedgerDatabaseHealthCheck.cs") })
        {
            string[] helper = ["new", item, "--module", "StockLedger", "-o", mapped];
            await Dotnet(root, helper);
            var added = Assert.Single(Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories).Except(before.Keys));
            Assert.Equal(Path.Combine(mapped, name), added);
            before.Add(added, await File.ReadAllBytesAsync(added));
            await RunDotnet(root, 73, helper);
            foreach (var (path, contents) in before)
                Assert.Equal(contents, await File.ReadAllBytesAsync(path));
        }

        // Only the scratch fixture opts in. Leave the generated IModule untouched.
        await File.WriteAllTextAsync(Path.Combine(module, "StockLedgerProbeModule.cs"), """
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using OpenNexus.Modules.StockLedger.Persistence;
            using OpenNexus.Platform.Core.Modules;

            public sealed class StockLedgerProbeModule : IModule
            {
                public string Id => "stockledger";
                public void RegisterServices(IServiceCollection services, IConfiguration configuration) =>
                    services.AddStockLedgerPersistence(configuration);
                public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
            }
            """);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(context));
        Assert.Equal(original, await File.ReadAllBytesAsync(file));
    }

    private static async Task VerifyDenialTests(string api, string root, string moduleProject)
    {
        var tests = Directory.CreateDirectory(Path.Combine(root, "tests")).FullName;
        var expected = new Dictionary<string, string>();
        foreach (var (query, kind) in new[] { ("GetStockSummary", "membership"), ("GetStockDetails", "guarded") })
        {
            var output = Path.Combine(tests, query);
            await Dotnet(root, "new", "crm-read-test", "--module", "StockItems2", "--query", query, "--kind", kind, "-o", output);
            Assert.Equal(Path.Combine(output, query + "QueryTests.cs"), Assert.Single(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)));
            expected.Add(kind, $"OpenNexusApi.Tests.Unit.StockItems2.{query}QueryTests.Starter_denies_direct_read");
        }

        var commandOutput = Path.Combine(tests, "AdjustStock");
        const string template = "crm-command-test";
        await RunDotnet(root, 102, "new", template, "--module", "StockItems2", "-o", commandOutput);
        await RunDotnet(root, 102, "new", template, "--command", "AdjustStock", "-o", commandOutput);
        foreach (var invalid in new[] { "9Invalid", "Bad.Name", "NUL", "CUSTOMERS", new string('A', 49) })
        {
            await Dotnet(root, "new", template, "--module", invalid, "--command", "AdjustStock", "-o", commandOutput);
            await Dotnet(root, "new", template, "--module", "StockItems2", "--command", invalid, "-o", commandOutput);
        }
        Assert.False(Directory.Exists(commandOutput) && Directory.EnumerateFileSystemEntries(commandOutput).Any());

        string[] generate = ["new", template, "--module", "StockItems2", "--command", "AdjustStock", "-o", commandOutput];
        await Dotnet(root, generate);
        var file = Assert.Single(Directory.EnumerateFiles(commandOutput, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(commandOutput, "AdjustStockCommandTests.cs"), file);
        var original = await File.ReadAllBytesAsync(file);
        await RunDotnet(root, 73, generate); // SDK refuses an overwrite without --force.
        Assert.Equal(original, await File.ReadAllBytesAsync(file));
        expected.Add("command", "OpenNexusApi.Tests.Unit.StockItems2.AdjustStockCommandTests.Starter_denies_direct_command");

        var guardedOutput = Path.Combine(tests, "RecordStock");
        await Dotnet(root, "new", template, "--module", "StockItems2", "--command", "RecordStock", "--guarded", "-o", guardedOutput);
        Assert.Equal(Path.Combine(guardedOutput, "RecordStockCommandTests.cs"),
            Assert.Single(Directory.EnumerateFiles(guardedOutput, "*", SearchOption.AllDirectories)));
        expected.Add("guardedCommand", "OpenNexusApi.Tests.Unit.StockItems2.RecordStockCommandTests.Starter_denies_direct_command");

        // Reuse the repository's xUnit settings only in scratch. Keep the host out of the project graph.
        var project = XDocument.Load(Path.Combine(api, "tests", "OpenNexusApi.Tests", "OpenNexusApi.Tests.csproj"));
        Assert.Single(project.Descendants("ProjectReference")).SetAttributeValue("Include", moduleProject);
        project.Descendants("PackageReference").Where(p => (string?)p.Attribute("Include") is not
            ("Microsoft.NET.Test.Sdk" or "xunit" or "xunit.runner.visualstudio")).Remove();
        var path = Path.Combine(tests, "Sample.Tests.csproj");
        project.Save(path);
        await Dotnet(root, "test", path, "-c", "Release", "--disable-build-servers",
            "--results-directory", tests, "--logger", "trx;LogFileName=sample.trx");

        // A successful dotnet test exit alone does not guarantee discovery.
        Dictionary<string, XElement> Results(string file)
        {
            var results = XDocument.Load(Path.Combine(tests, file)).Descendants()
                .Where(e => e.Name.LocalName == "UnitTestResult").ToDictionary(e => e.Attribute("testName")!.Value);
            Assert.Equal(expected.Values.Order(), results.Keys.Order());
            return results;
        }
        Assert.All(Results("sample.trx").Values, r => Assert.Equal("Passed", r.Attribute("outcome")?.Value));

        // Rebuild only the scratch test graph with one returning handler at a time.
        await VerifyReturningHandler("guarded", "GetStockDetails", "Query", "Response");
        await VerifyReturningHandler("command", "AdjustStock", "Command", "Outcome");

        async Task VerifyReturningHandler(string kind, string stem, string suffix, string result)
        {
            var handler = Path.Combine(Path.GetDirectoryName(moduleProject)!, "Features", stem, stem + suffix + ".cs");
            const string denial = "throw new RequestAccessDeniedException();";
            var source = await File.ReadAllTextAsync(handler);
            Assert.Equal(2, source.Split(denial).Length);
            var replacement = $"return ValueTask.FromResult(new {stem}{result}());";
            await File.WriteAllTextAsync(handler, source.Replace(denial, replacement));

            var report = $"{kind}-negative.trx";
            await RunDotnet(root, 1, "test", path, "-c", "Release", "--no-restore", "--disable-build-servers",
                "--results-directory", tests, "--logger", $"trx;LogFileName={report}");
            var negative = Results(report);
            foreach (var (key, name) in expected)
                Assert.Equal(key == kind ? "Failed" : "Passed", negative[name].Attribute("outcome")?.Value);

            var failed = negative[expected[kind]];
            var ns = failed.Name.Namespace;
            var message = failed.Element(ns + "Output")?.Element(ns + "ErrorInfo")?.Element(ns + "Message")?.Value;
            Assert.Contains("No exception was thrown", message);
            Assert.Contains(nameof(RequestAccessDeniedException), message);
            await File.WriteAllTextAsync(handler, source);
        }
    }

    private static PermissionDefinition VerifyGuardedQuery(Assembly sample, string name, string key)
    {
        var (request, _) = VerifyQuery(sample, name, typeof(HumanPermissionRequest<>));
        var property = request.GetType().GetProperty("RequiredPermission", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(property);
        var definition = Assert.IsType<PermissionDefinition>(property.GetValue(null));
        Assert.Equal(key, definition.Name);
        Assert.Equal(new RequestAccess(true, key, true), request.Access);
        return definition;
    }

    private static (IApplicationRequest Request, MethodInfo Handle) VerifyQuery(Assembly sample, string name, Type baseType)
    {
        var prefix = $"OpenNexus.Modules.StockItems2.Features.{name}.{name}";
        var query = sample.GetType(prefix + "Query", throwOnError: true)!;
        var response = sample.GetType(prefix + "Response", throwOnError: true)!;
        var handler = sample.GetType(prefix + "Handler", throwOnError: true)!;
        Assert.Equal(baseType.MakeGenericType(response), query.BaseType);
        var request = Assert.IsAssignableFrom<IApplicationRequest>(Activator.CreateInstance(query));
        var handle = handler.GetMethod("Handle", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.NotNull(handle);
        Assert.Equal(new[] { query, typeof(CancellationToken) }, handle.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(typeof(ValueTask<>).MakeGenericType(response), handle.ReturnType);
        return (request, handle);
    }

    private static async Task GenerateItems(string root, string module, string template, string[] names, string suffix, params string[] options)
    {
        var source = Path.Combine(root, "src");
        var folder = Path.Combine(module, template == "crm-metadata" ? "Metadata" : "Features");
        var invalidOutput = Path.Combine(folder, names[0]);
        var before = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        foreach (var invalid in new[] { "9Invalid", "Bad.Name", "bad-name", "NUL", "CUSTOMERS", new string('A', 49) })
        {
            await Dotnet(root, ["new", template, "--module", "StockItems2", "-n", invalid, "-o", invalidOutput, .. options]);
            await Dotnet(root, ["new", template, "--module", invalid, "-n", names[0], "-o", invalidOutput, .. options]);
            Assert.False(Directory.Exists(invalidOutput) && Directory.EnumerateFileSystemEntries(invalidOutput).Any());
        }

        foreach (var name in names)
        {
            var output = Path.Combine(folder, name);
            await Dotnet(root, ["new", template, "--module", "StockItems2", "-n", name, "-o", output, .. options]);
            var added = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Except(before.Keys);
            var file = Assert.Single(added);
            Assert.Equal(Path.Combine(output, name + suffix + ".cs"), file);
            before.Add(file, await File.ReadAllBytesAsync(file));
        }
        foreach (var (path, bytes) in before)
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    private static Task Dotnet(string root, params string[] args) => RunDotnet(root, 0, args);

    private static async Task RunDotnet(string root, int expectedExitCode, params string[] args)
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
        Assert.True(process.ExitCode == expectedExitCode, await stdout + await stderr);
    }
}
