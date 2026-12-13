using System.Text;
using AnalyseDocs.Web;

internal static class CategoryStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ReservedNames = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })],
        Names);
    private static string PathName => Path.Combine(LocalStorage.DataDirectory, "categories.json");
    private static string DefaultsMarker => Path.Combine(LocalStorage.DataDirectory, "categories-defaults-v2.json");
    private static readonly string[] AddedDefaults =
    [
        "Rente", "Vorsorge", "Bildung", "Familie", "Wohnen", "Energie und Versorgung",
        "Telekommunikation", "Fahrzeuge", "Reisen", "Mitgliedschaften"
    ];

    internal static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name != name.Trim()
            || name.EndsWith('.') || name is "." or ".."
            || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            return false;
        return !ReservedNames.Contains(name.Split('.')[0]);
    }

    internal static string Normalize(string? name)
    {
        string value = (name ?? "").Trim().Normalize(NormalizationForm.FormC);
        if (!IsSafeName(value))
            throw new ArgumentException("Kategoriename ungültig. Bitte einen Ordnernamen ohne /, \\, : oder andere Sonderzeichen verwenden (maximal 80 Zeichen).");
        return value;
    }

    internal static async Task<List<string>> LoadAsync()
    {
        await Gate.WaitAsync();
        try { return await LoadCoreAsync(); }
        finally { Gate.Release(); }
    }

    private static async Task<List<string>> LoadCoreAsync()
    {
        string path = PathName;
        if (!File.Exists(path)) return [.. ArchivePlan.Categories];
        List<string> categories = await LocalStorage.ReadAsync<List<string>>(path);
        if (categories.Count == 0 || categories.Any(name => !IsSafeName(name))
            || categories.Distinct(Names).Count() != categories.Count
            || !categories.Contains("Sonstiges", StringComparer.Ordinal))
            throw new InvalidOperationException("Die gespeicherte Kategorienliste ist ungültig.");
        if (!File.Exists(DefaultsMarker))
        {
            foreach (string name in AddedDefaults)
                if (!categories.Contains(name, Names)) categories.Add(name);
            await LocalStorage.WriteAsync(path, categories);
            await LocalStorage.WriteAsync(DefaultsMarker, true);
        }
        return categories;
    }

    internal static async Task AddAsync(string? name)
    {
        string value = Normalize(name);
        await UpdateAsync(categories =>
        {
            if (categories.Contains(value, Names))
                throw new InvalidOperationException("Diese Kategorie existiert bereits.");
            categories.Add(value);
        });
    }

    internal static async Task RenameAsync(string? oldName, string? newName)
    {
        string previous = Normalize(oldName);
        string value = Normalize(newName);
        await UpdateAsync(categories =>
        {
            int index = categories.FindIndex(item => string.Equals(item, previous, StringComparison.Ordinal));
            if (index < 0) throw new InvalidOperationException("Die Kategorie wurde nicht gefunden.");
            if (previous == "Sonstiges") throw new InvalidOperationException("Die Kategorie Sonstiges wird als Rückfall benötigt.");
            if (categories.Where((_, i) => i != index).Contains(value, Names))
                throw new InvalidOperationException("Diese Kategorie existiert bereits.");
            categories[index] = value;
        });
    }

    internal static async Task DeleteAsync(string? name)
    {
        string value = Normalize(name);
        await UpdateAsync(categories =>
        {
            if (value == "Sonstiges") throw new InvalidOperationException("Die Kategorie Sonstiges wird als Rückfall benötigt.");
            if (!categories.Remove(value)) throw new InvalidOperationException("Die Kategorie wurde nicht gefunden.");
        });
    }

    private static async Task UpdateAsync(Action<List<string>> update)
    {
        await Gate.WaitAsync();
        try
        {
            List<string> categories = await LoadCoreAsync();
            update(categories);
            await LocalStorage.WriteAsync(PathName, categories);
            if (!File.Exists(DefaultsMarker)) await LocalStorage.WriteAsync(DefaultsMarker, true);
        }
        finally { Gate.Release(); }
    }
}
