using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

internal static class SmbPaths
{
    private static readonly ConcurrentDictionary<string, string> Mounts = new(StringComparer.Ordinal);
    private static readonly object MountLock = new();

    internal static bool IsSmb(string path) => path.StartsWith("smb://", StringComparison.OrdinalIgnoreCase);

    internal static string Normalize(string path)
    {
        var (root, parts) = Parse(path);
        return root + (parts.Length == 0 ? "" : "/" + string.Join("/", parts.Select(Uri.EscapeDataString)));
    }

    internal static string Resolve(string path)
    {
        var (root, parts) = Parse(path);
        if (!OperatingSystem.IsLinux())
            throw new InvalidOperationException("SMB-Adressen benötigen eine Linux-Desktop-Sitzung mit GVFS.");
        string mount;
        lock (MountLock)
        {
            if (!Mounts.TryGetValue(root, out mount!) || !Directory.Exists(mount))
            {
                mount = FindMount(root);
                Mounts[root] = mount;
            }
        }
        return Path.GetFullPath(Path.Combine([mount, .. parts]));
    }

    internal static string Child(string root, string relative)
    {
        string normalized = Normalize(root);
        if (relative == ".") return normalized;
        string[] parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is "." or ".." || part.Contains('\\')))
            throw new InvalidOperationException("Ungültiger SMB-Unterordner.");
        return normalized + "/" + string.Join("/", parts.Select(Uri.EscapeDataString));
    }

    internal static string? Parent(string path)
    {
        var (root, parts) = Parse(path);
        return parts.Length == 0 ? null
            : root + (parts.Length == 1 ? "" : "/" + string.Join("/", parts[..^1].Select(Uri.EscapeDataString)));
    }

    private static (string Root, string[] Parts) Parse(string path)
    {
        if (!Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) || !uri.Scheme.Equals("smb", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !uri.IsDefaultPort)
            throw new ArgumentException("Ungültige SMB-Adresse. Bitte smb://server/freigabe ohne Zugangsdaten angeben.");
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString).ToArray();
        if (segments.Length == 0 || segments.Any(part => part is "." or ".."
            || part.IndexOfAny(['/', '\\']) >= 0 || part.Any(char.IsControl)))
            throw new ArgumentException("Ungültiger Pfad in der SMB-Adresse.");
        string root = "smb://" + uri.Authority + "/" + Uri.EscapeDataString(segments[0]);
        return (root, segments[1..]);
    }

    private static string FindMount(string root)
    {
        string? local = GetLocalMount(root);
        if (local is null)
        {
            RunGio("mount", root);
            local = GetLocalMount(root);
        }
        if (local is null)
            throw new IOException("SMB-Freigabe nicht verfügbar. Bitte Netzwerk prüfen und die Freigabe einmal im Dateimanager öffnen; anschließend erneut versuchen.");
        return local;
    }

    private static string? GetLocalMount(string root)
    {
        var (exit, output) = RunGio("info", "-a", "standard::type", root);
        if (exit != 0) return null;
        const string prefix = "local path: ";
        string? line = output.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (line is null)
            throw new IOException("Die SMB-Freigabe hat keinen lokalen GVFS-FUSE-Pfad. Bitte GVFS-FUSE und die Desktop-Sitzung prüfen.");
        string path = line[prefix.Length..].TrimEnd('\r');
        return Path.IsPathFullyQualified(path) && Directory.Exists(path) ? path : null;
    }

    private static (int Exit, string Output) RunGio(params string[] arguments)
    {
        var start = new ProcessStartInfo("gio")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        start.Environment["LC_ALL"] = "C";
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("gio konnte nicht gestartet werden.");
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                throw new IOException("Zeitüberschreitung beim Verbinden der SMB-Freigabe. Bitte Netzwerk und Dateimanager prüfen.");
            }
            Task.WaitAll(output, error);
            return (process.ExitCode, output.Result);
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Das Programm gio ist nicht verfügbar. Für SMB wird GVFS mit gio benötigt.", ex);
        }
    }
}
