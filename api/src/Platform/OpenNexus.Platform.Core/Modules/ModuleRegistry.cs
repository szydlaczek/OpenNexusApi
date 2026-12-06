namespace OpenNexus.Platform.Core.Modules;

public sealed record ModuleRegistry(IReadOnlyList<IModule> Modules);
