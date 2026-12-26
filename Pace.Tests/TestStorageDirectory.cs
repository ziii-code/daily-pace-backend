namespace Pace.Tests;

internal static class TestStorageDirectory
{
    public static string NewPath(string prefix)
    {
        // Resolve links only in the trusted temp base, including ancestors such as macOS /var.
        var temp = Resolve(new DirectoryInfo(Path.GetTempPath()));
        return Path.Combine(temp.FullName, prefix + Guid.NewGuid().ToString("N"));
    }

    private static DirectoryInfo Resolve(DirectoryInfo directory)
    {
        if (directory.Parent is not { } parent)
            return directory;

        var current = new DirectoryInfo(Path.Combine(Resolve(parent).FullName, directory.Name));
        return current.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target
            ? Resolve(target)
            : current;
    }
}
