namespace AnalyseDocs.Web;

internal sealed record DirectoryItem(string Name, string Path);
internal sealed record DirectoryListing(string Path, string? Parent, IReadOnlyList<DirectoryItem> Directories);

internal static class DirectoryBrowser
{
    public static DirectoryListing List(string? path)
    {
        string requested = string.IsNullOrWhiteSpace(path)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : path;
        if (string.IsNullOrWhiteSpace(requested))
            throw new InvalidOperationException("Das Benutzerverzeichnis konnte nicht ermittelt werden.");

        bool smb = SmbPaths.IsSmb(requested);
        string current = smb ? SmbPaths.Normalize(requested) : Path.TrimEndingDirectorySeparator(ArchivePlan.LocalPath(requested));
        string local = ArchivePlan.LocalPath(current);
        var directories = Directory.EnumerateDirectories(local)
            .Select(directory => new DirectoryItem(Path.GetFileName(directory),
                smb ? SmbPaths.Child(current, Path.GetRelativePath(local, directory)) : directory))
            .OrderBy(directory => directory.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(directory => directory.Name, StringComparer.Ordinal)
            .ToArray();
        return new DirectoryListing(current, smb ? SmbPaths.Parent(current) : Directory.GetParent(current)?.FullName, directories);
    }
}
