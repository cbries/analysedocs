using System.Globalization;

return await App.RunAsync(args);

internal static class App
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length == 0 || args.Contains("--help"))
            {
                Console.WriteLine("""
                    AnalyseDocs - lokale PDF-Archivierung

                    Vorschau erstellen:
                      dotnet run -- --input ORDNER --output ARCHIV --plan PLAN.json
                        [--model gemma4:e4b] [--max-pages 3] [--limit ANZAHL] [--reanalyze]

                    Geprüfte Vorschau ausführen (standardmäßig kopieren):
                      dotnet run -- --apply PLAN.json [--move]

                    Ollama muss lokal auf 127.0.0.1:11434 laufen. PDFs und Word-Dateien (.doc, .docx)
                    werden rekursiv gesucht; für Word wird LibreOffice Writer benötigt.
                    """);
                return 0;
            }

            var options = Parse(args);
            if (options.TryGetValue("--apply", out var planPath))
            {
                CheckOptions(options, "--apply", "--move");
                await ArchivePlan.ApplyAsync(planPath!, options.ContainsKey("--move"));
                return 0;
            }

            CheckOptions(options, "--input", "--output", "--plan", "--model", "--max-pages", "--limit", "--reanalyze");
            string input = Required(options, "--input");
            string output = Required(options, "--output");
            string plan = Required(options, "--plan");
            string model = options.GetValueOrDefault("--model") ?? "gemma4:e4b";
            int maxPages = Number(options, "--max-pages", 3);
            int limit = Number(options, "--limit", int.MaxValue);
            return await ArchivePlan.CreateAsync(input, output, plan, model, maxPages, limit, options.ContainsKey("--reanalyze"));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                                   or InvalidOperationException or HttpRequestException
                                   or System.Text.Json.JsonException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Fehler: {ex.Message}");
            return 1;
        }
    }

    private static Dictionary<string, string?> Parse(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal) || result.ContainsKey(key))
                throw new ArgumentException($"Ungültige oder doppelte Option: {key}");
            if (key is "--move" or "--reanalyze")
                result.Add(key, null);
            else if (++i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal))
                result.Add(key, args[i]);
            else
                throw new ArgumentException($"Wert für {key} fehlt.");
        }
        return result;
    }

    private static void CheckOptions(Dictionary<string, string?> options, params string[] allowed)
    {
        foreach (string key in options.Keys)
            if (!allowed.Contains(key))
                throw new ArgumentException($"Option {key} ist hier nicht zulässig.");
    }

    private static string Required(Dictionary<string, string?> options, string key) =>
        options.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Option {key} fehlt.");

    private static int Number(Dictionary<string, string?> options, string key, int fallback)
    {
        if (!options.TryGetValue(key, out string? value)) return fallback;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1)
            throw new ArgumentException($"{key} muss eine positive ganze Zahl sein.");
        return number;
    }
}
