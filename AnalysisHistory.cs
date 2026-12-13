using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class AnalysisHistory
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly Dictionary<string, string> entries = new(StringComparer.Ordinal);

    internal static string DataDirectory => Path.GetFullPath(
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnalyseDocs")
            : Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR")!);

    private static string Key(string file, string sha256)
    {
        string name = SmbPaths.IsSmb(file) ? Uri.UnescapeDataString(Path.GetFileName(file)) : Path.GetFileName(file);
        if (OperatingSystem.IsWindows()) name = name.ToUpperInvariant();
        return name + "\0" + sha256.ToUpperInvariant();
    }

    internal string? Find(string file, string sha256) =>
        entries.GetValueOrDefault(Key(file, sha256));

    internal void Add(PlanEntry entry, string planPath) =>
        entries.TryAdd(Key(entry.Source, entry.Sha256), planPath);

    private static string ReferencePath(string planPath)
    {
        planPath = Path.GetFullPath(planPath);
        string normalized = OperatingSystem.IsWindows() ? planPath.ToUpperInvariant() : planPath;
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))) + ".json";
        return Path.Combine(DataDirectory, "plan-references", name);
    }

    internal static void UnregisterPlan(string planPath)
    {
        try { File.Delete(ReferencePath(planPath)); }
        catch (DirectoryNotFoundException) { }
    }

    internal static async Task RegisterPlanAsync(string planPath)
    {
        planPath = Path.GetFullPath(planPath);
        string directory = Path.Combine(DataDirectory, "plan-references");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string destination = ReferencePath(planPath);
        if (File.Exists(destination)) return;
        string temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options))
                await JsonSerializer.SerializeAsync(stream, planPath);
            try { File.Move(temporary, destination, overwrite: false); }
            catch (IOException) when (File.Exists(destination)) { }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static async Task<AnalysisHistory> LoadAsync(string? excludedPlan = null, CancellationToken token = default)
    {
        var history = new AnalysisHistory();
        var plans = new HashSet<string>(Paths);
        string defaultPlans = Path.Combine(DataDirectory, "plans");
        if (Directory.Exists(defaultPlans))
            foreach (string path in Directory.EnumerateFiles(defaultPlans, "plan-*.json")) plans.Add(Path.GetFullPath(path));
        string references = Path.Combine(DataDirectory, "plan-references");
        if (Directory.Exists(references))
        {
            foreach (string reference in Directory.EnumerateFiles(references, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                await using var stream = File.OpenRead(reference);
                string path = await JsonSerializer.DeserializeAsync<string>(stream, JsonOptions, token)
                    ?? throw new InvalidOperationException($"Ungültiger Planverweis: {reference}");
                if (!Path.IsPathFullyQualified(path))
                    throw new InvalidOperationException($"Ungültiger Planverweis: {reference}");
                plans.Add(Path.GetFullPath(path));
            }
        }
        foreach (string path in plans.Order(Paths))
        {
            token.ThrowIfCancellationRequested();
            if (excludedPlan is not null && Paths.Equals(path, Path.GetFullPath(excludedPlan))) continue;
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"Warnung: Registrierter Analyseplan fehlt und wird nicht für den Abgleich verwendet: {path}");
                continue;
            }
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            PlanDocument plan;
            try
            {
                plan = await JsonSerializer.DeserializeAsync<PlanDocument>(stream, JsonOptions, token)
                    ?? throw new InvalidOperationException("Der Plan ist leer.");
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Gespeicherter Analyseplan ist ungültig: {path}", ex);
            }
            if (plan.Version != 1 || plan.Entries is null)
                throw new InvalidOperationException($"Gespeicherter Analyseplan ist ungültig: {path}");
            foreach (PlanEntry entry in plan.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.Source)
                    || entry.Sha256 is null || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidOperationException($"Gespeicherter Analyseplan enthält ungültige Dateidaten: {path}");
                history.Add(entry, path);
            }
        }
        return history;
    }
}
