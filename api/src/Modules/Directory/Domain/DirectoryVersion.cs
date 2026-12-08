using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Domain;

internal static class DirectoryVersion
{
    public static void Ensure(long actual, long expected)
    {
        if (expected <= 0 || actual != expected || actual == long.MaxValue)
            throw new DomainException("directory_version_conflict", "The record has changed. Reload it before editing.");
    }
}
