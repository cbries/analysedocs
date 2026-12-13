using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class ArchivePlan
{
    public static readonly string[] Categories =
    [
        "Rechnungen", "Quittungen", "Kinder", "Bank", "Versicherungen",
        "Gesundheit", "Behörden", "Verträge", "Arbeit und Gehalt",
        "Finanzen und Steuern", "Post und Zugangsdaten", "Sonstiges",
        "Rente", "Vorsorge", "Bildung", "Familie", "Wohnen", "Energie und Versorgung",
        "Telekommunikation", "Fahrzeuge", "Reisen", "Mitgliedschaften"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static async Task<int> CreateAsync(string input, string output, string planPath, string model, int maxPages, int limit,
        bool reanalyze = false)
    {
        input = NormalizeInput(input);
        output = NormalizeInput(output);
        string localOutput = LocalOutputPath(output);
        planPath = Path.GetFullPath(planPath);
        if (!Directory.Exists(LocalPath(input))) throw new ArgumentException($"Eingabeordner existiert nicht: {input}");
        if (PathComparer.Equals(LocalPath(input), localOutput)) throw new ArgumentException("Eingabe- und Archivordner müssen verschieden sein.");
        if (File.Exists(planPath)) throw new IOException($"Die Plandatei existiert bereits: {planPath}");

        var files = FindFiles(input, output).Take(limit).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("Keine PDF- oder Word-Dateien im Eingabeordner gefunden.");

        var history = reanalyze ? new AnalysisHistory() : await AnalysisHistory.LoadAsync();
        IReadOnlyList<string> categories = await CategoryStore.LoadAsync();
        using var analyzer = new DocumentAnalyzer(model, maxPages, categories);
        bool modelChecked = false;
        var entries = new List<PlanEntry>();
        var destinations = new HashSet<string>(PathComparer);
        int failures = 0, skipped = 0;
        foreach (string file in files)
        {
            try
            {
                string hash = await HashAsync(file);
                string? previousPlan = reanalyze ? null : history.Find(file, hash);
                if (previousPlan is not null)
                {
                    skipped++;
                    Console.WriteLine($"Übersprungen: {file} (bereits analysiert in {previousPlan})");
                    continue;
                }
                if (!modelChecked) { await analyzer.CheckModelAsync(); modelChecked = true; }
                Console.WriteLine($"Analysiere {file} ...");
                var entry = await AnalyzeOneAsync(file, input, output, analyzer, destinations);
                entries.Add(entry);
                history.Add(entry, planPath);
                Console.WriteLine($"  -> {Path.Combine(entry.Category, entry.FileName)}");
                Console.WriteLine($"  Begründung: {entry.Reason}");
                if (entry.CategorySuggestion is not null)
                    Console.WriteLine($"  Neuer Kategorievorschlag (nicht übernommen): {entry.CategorySuggestion}");
                if (entry.TaxSuggested == true)
                    Console.WriteLine($"  Möglicherweise steuerrelevant (nicht bestätigt): {entry.TaxReason}");
                if (entry.Date is null) Console.WriteLine("  Achtung: kein verlässliches Datum erkannt.");
                if (entry.DateSource is not null)
                    Console.WriteLine($"  Achtung: Ersatzdatum aus {DateSourceLabel(entry.DateSource)}; kein belegtes Dokumentdatum.");
                if (entry.AnalyzedPages < entry.Pages)
                    Console.WriteLine($"  Achtung: nur {entry.AnalyzedPages} von {entry.Pages} Seiten analysiert.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or HttpRequestException or JsonException or TaskCanceledException or ArgumentException)
            {
                failures++;
                Console.Error.WriteLine($"  FEHLER bei {file}: {ex.Message}");
            }
        }

        if (entries.Count == 0 && failures == 0 && skipped > 0)
        {
            Console.WriteLine($"Alle {skipped} Dateien wurden bereits analysiert; kein neuer Plan erstellt.");
            return 0;
        }
        if (entries.Count == 0) throw new InvalidOperationException("Keine Datei konnte analysiert werden; kein Plan erstellt.");
        var document = new PlanDocument(1, input, output, model, entries, maxPages, limit == int.MaxValue ? null : limit, reanalyze);
        await using (var stream = new FileStream(planPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(stream, document, JsonOptions);
        try { await AnalysisHistory.RegisterPlanAsync(planPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Plan gespeichert, aber nicht für spätere Analysen registriert: {planPath}", ex);
        }
        Console.WriteLine($"\nPlan gespeichert: {planPath} ({entries.Count} Einträge, {skipped} übersprungen, {failures} Fehler).");
        Console.WriteLine("Plan prüfen; anschließend mit --apply ausführen. Standard: Kopieren.");
        return failures == 0 ? 0 : 1;
    }

    internal static string[] FindFiles(string input, string output)
    {
        string requested = NormalizeInput(input);
        string localInput = LocalPath(requested);
        output = LocalOutputPath(output);
        if (!Directory.Exists(localInput)) throw new ArgumentException($"Eingabeordner existiert nicht: {input}");
        if (PathComparer.Equals(localInput, output)) throw new ArgumentException("Eingabe- und Archivordner müssen verschieden sein.");
        RejectSymlinks(localInput, localInput);
        return Directory.EnumerateFiles(localInput, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }).Where(path => IsSupportedFile(path) && !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal)
                        && !IsWithin(path, output))
          .Order(PathComparer)
          .Select(path => SmbPaths.IsSmb(requested) ? SmbPaths.Child(requested, Path.GetRelativePath(localInput, path)) : path)
          .ToArray();
    }

    internal static string[] FindFiles(IEnumerable<string> inputs, string output) =>
        inputs.SelectMany(input => FindFiles(input, output)).DistinctBy(LocalPath, PathComparer).ToArray();

    internal static string NormalizeInput(string path) => SmbPaths.IsSmb(path) ? SmbPaths.Normalize(path) : Path.GetFullPath(path);
    internal static string LocalPath(string path) => SmbPaths.IsSmb(path) ? SmbPaths.Resolve(path) : Path.GetFullPath(path);
    internal static string LocalOutputPath(string path) => LocalPath(path);

    internal static bool IsSupportedFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".doc" or ".docx";
    internal static bool MatchesSourceExtension(string source, string destination) =>
        IsSupportedFile(source) && string.Equals(Path.GetExtension(source), Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> InputRoots(PlanDocument plan)
    {
        if (string.IsNullOrWhiteSpace(plan.Input)
            || plan.Inputs is { Count: 0 }
            || plan.Inputs?.Any(string.IsNullOrWhiteSpace) == true)
            throw new InvalidOperationException("Der Plan enthält ungültige Eingabeordner.");
        var inputs = plan.Inputs ?? [plan.Input];
        if (!PathComparer.Equals(NormalizeInput(inputs[0]), NormalizeInput(plan.Input)))
            throw new InvalidOperationException("Der erste Eingabeordner stimmt nicht mit dem Plan überein.");
        return inputs;
    }

    internal static string SourceRoot(IEnumerable<string> inputs, string source)
    {
        source = LocalPath(source);
        return inputs.Select(LocalPath).FirstOrDefault(input => IsWithin(source, input))
            ?? throw new InvalidOperationException("Ungültiger Quellpfad im Plan.");
    }

    internal static async Task<PlanEntry> AnalyzeOneAsync(string file, string input, string output,
        IDocumentAnalyzer analyzer, HashSet<string> destinations, Func<Analysis, Analysis>? adjust = null,
        CancellationToken cancellationToken = default)
    {
        string localFile = LocalPath(file);
        string hash = await HashAsync(localFile, cancellationToken);
        string sourceFolder = Path.GetRelativePath(LocalPath(input), Path.GetDirectoryName(localFile)!);
        Analysis original = await analyzer.AnalyzeAsync(localFile, sourceFolder == "." ? null : sourceFolder, cancellationToken);
        Analysis analysis = adjust?.Invoke(original) ?? original;
        string date = ParseDate(analysis.Date);
        FallbackDate? fallback = date == "Ohne-Datum" ? FindFallbackDate(localFile) : null;
        if (fallback is not null) date = fallback.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (hash != await HashAsync(file, cancellationToken))
            throw new IOException("Die Datei wurde während der Analyse verändert.");
        string title = SafeTitle(analysis.Title);
        string stem = $"{date}-{title}";
        string extension = Path.GetExtension(localFile).ToLowerInvariant();
        string name = stem + extension;
        int suffix = 2;
        string localOutput = LocalOutputPath(output);
        while (File.Exists(Path.Combine(localOutput, analysis.Category, name))
               || !destinations.Add(Path.Combine(analysis.Category, name)))
            name = $"{stem}-{suffix++}{extension}";
        string suggestedName = $"{ParseDate(original.Date)}-{SafeTitle(original.Title)}{extension}";
        return new PlanEntry(file, analysis.Category, name, hash,
            date == "Ohne-Datum" ? null : DateOnly.ParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            analysis.Reason, analysis.Pages, analysis.AnalyzedPages, original.Category, suggestedName, fallback?.Source,
            analysis.CategorySuggestion, analysis.TaxSuggested, analysis.TaxReason);
    }

    internal sealed record FallbackDate(DateOnly Date, string Source);

    internal static bool TryFilenameDate(string file, out DateOnly date)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        Match match = Regex.Match(name, @"^(?<date>\d{8}|\d{4}[-_.]\d{2}[-_.]\d{2})(?=$|[-_.\s])",
            RegexOptions.CultureInvariant);
        if (!match.Success) { date = default; return false; }
        return DateOnly.TryParseExact(match.Groups["date"].Value,
            ["yyyyMMdd", "yyyy-MM-dd", "yyyy_MM_dd", "yyyy.MM.dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    internal static FallbackDate? FindFallbackDate(string file)
    {
        var metadata = new FileInfo(file);
        if (!metadata.Exists) throw new FileNotFoundException("Quelldatei nicht gefunden.", file);
        return SelectFallbackDate(metadata.LastWriteTime, file, metadata.CreationTime, DateOnly.FromDateTime(DateTime.Now));
    }

    internal static FallbackDate? SelectFallbackDate(DateTime modified, string file, DateTime created, DateOnly today)
    {
        static bool Usable(DateTime value, DateOnly today) =>
            value != DateTime.MinValue && value.ToUniversalTime() != DateTime.FromFileTimeUtc(0)
            && DateOnly.FromDateTime(value) <= today;
        if (Usable(modified, today)) return new(DateOnly.FromDateTime(modified), "file-modified");
        if (TryFilenameDate(file, out DateOnly fromName) && fromName <= today) return new(fromName, "filename");
        if (Usable(created, today)) return new(DateOnly.FromDateTime(created), "file-created");
        return null;
    }

    private static string DateSourceLabel(string source) => source switch
    {
        "filename" => "dem Dateinamen",
        "file-created" => "dem Erstellungsdatum der Datei",
        "file-modified" => "dem Änderungsdatum der Datei",
        _ => "einer Ersatzquelle"
    };

    public static async Task ApplyAsync(string planPath, bool move)
    {
        await using var stream = File.OpenRead(planPath);
        var plan = await JsonSerializer.DeserializeAsync<PlanDocument>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Der Plan ist leer.");
        await ApplyAsync(plan, move);
    }

    internal static async Task ApplyAsync(PlanDocument plan, bool move, Func<int, string?, Task>? progress = null,
        Func<ArchiveExecutionEntry, Task>? onResult = null)
    {
        if (plan.Version != 1 || string.IsNullOrWhiteSpace(plan.Input) || string.IsNullOrWhiteSpace(plan.Output)
            || plan.Entries is null || plan.Entries.Count == 0)
            throw new InvalidOperationException("Ungültiger oder nicht unterstützter Plan.");
        var inputs = InputRoots(plan).Select(LocalPath).ToArray();
        string output = LocalOutputPath(plan.Output);
        if (inputs.Any(input => !Directory.Exists(input) || PathComparer.Equals(input, output)))
            throw new InvalidOperationException("Ungültige Eingabe- oder Archivordner im Plan.");

        var sources = new HashSet<string>(PathComparer);
        var destinations = new HashSet<string>(PathComparer);
        var operations = new List<(string Source, string OriginalSource, string Destination, string? TaxDestination, string Hash, bool Smb, string? Error)>();
        foreach (PlanEntry entry in plan.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Source) || string.IsNullOrWhiteSpace(entry.FileName)
                || string.IsNullOrWhiteSpace(entry.Sha256) || !CategoryStore.IsSafeName(entry.Category)
                || Path.GetFileName(entry.FileName) != entry.FileName
                || !MatchesSourceExtension(entry.Source, entry.FileName)
                || !IsSafeFileName(entry.FileName))
                throw new InvalidOperationException("Der Plan enthält einen ungültigen Eintrag.");
            string source = LocalPath(entry.Source);
            string input = SourceRoot(inputs, source);
            string destination = Path.Combine(output, entry.Category, entry.FileName);
            string? taxRelative = TaxRelativePath(entry);
            string? taxDestination = taxRelative is null ? null : Path.Combine(output, taxRelative);
            if (!IsWithin(source, input) || IsWithin(source, output) || !sources.Add(source) || !destinations.Add(destination))
                throw new InvalidOperationException($"Ungültiger oder doppelter Quell-/Zielpfad: {source}");
            if (taxDestination is not null && !destinations.Add(taxDestination))
                throw new InvalidOperationException($"Doppeltes Steuerziel im Plan: {taxDestination}");
            RejectSymlinks(input, source);
            RejectSymlinks(output, Path.GetDirectoryName(destination)!);
            if (taxDestination is not null) RejectSymlinks(output, Path.GetDirectoryName(taxDestination)!);
            string? preflightError = null;
            try
            {
                string? collision = ExistingTarget(destination, taxDestination);
                if (collision is not null && onResult is null) throw new IOException(collision);
                if (collision is null)
                {
                    if (!File.Exists(source)) throw new IOException($"Quelldatei fehlt: {source}");
                    if (await HashAsync(source) != entry.Sha256)
                        throw new IOException($"Quelldatei hat sich seit der Analyse verändert: {source}");
                }
            }
            catch (Exception ex) when (onResult is not null && ex is (IOException or UnauthorizedAccessException))
            {
                preflightError = ex.Message;
            }
            if (entry.Date is not null && TryParseDocumentDate(entry.Date, out DateOnly entryDate)
                && entryDate > DateOnly.FromDateTime(DateTime.Now))
                Console.Error.WriteLine($"Warnung: Das Datum im Plan liegt in der Zukunft; bitte prüfen: {entry.FileName}");
            operations.Add((source, entry.Source, destination, taxDestination, entry.Sha256,
                SmbPaths.IsSmb(entry.Source) || SmbPaths.IsSmb(plan.Output), preflightError));
        }

        int processed = 0;
        foreach (var (source, originalSource, destination, taxDestination, hash, smb, preflightError) in operations)
        {
            if (progress is not null) await progress(processed, source);
            ArchiveExecutionEntry result;
            bool writing = false;
            try
            {
                string? collision = ExistingTarget(destination, taxDestination);
                if (collision is not null)
                {
                    if (onResult is null) throw new IOException(collision);
                    result = new ArchiveExecutionEntry(originalSource, destination, "skipped", collision);
                }
                else if (preflightError is not null)
                    result = new ArchiveExecutionEntry(originalSource, destination, "failed", preflightError);
                else
                {
                    if (await HashAsync(source) != hash) throw new IOException($"Quelldatei wurde verändert: {source}");
                    string directory = Path.GetDirectoryName(destination)!;
                    RejectSymlinks(output, directory);
                    Directory.CreateDirectory(directory);
                    if (taxDestination is not null)
                    {
                        string taxDirectory = Path.GetDirectoryName(taxDestination)!;
                        RejectSymlinks(output, taxDirectory);
                        Directory.CreateDirectory(taxDirectory);
                        writing = true;
                        if (smb) await CopyStreamAsync(source, taxDestination);
                        else File.Copy(source, taxDestination, overwrite: false);
                        Console.WriteLine($"Steuerkopie: {source} -> {taxDestination}");
                    }
                    writing = true;
                    if (smb)
                    {
                        await CopyStreamAsync(source, destination);
                        if (move)
                        {
                            if (await HashAsync(destination) != hash || await HashAsync(source) != hash)
                                throw new IOException($"Kopie oder Quelldatei wurde verändert; die Quelle bleibt erhalten: {source}");
                            File.Delete(source);
                        }
                    }
                    else if (move)
                        File.Move(source, destination, overwrite: false);
                    else
                        File.Copy(source, destination, overwrite: false);
                    Console.WriteLine($"{(move ? "Verschoben" : "Kopiert")}: {source} -> {destination}");
                    string success = move ? "Verschoben" : "Kopiert";
                    if (taxDestination is not null) success += $" · Steuerkopie: {taxDestination}";
                    result = new ArchiveExecutionEntry(originalSource, destination, "success", success);
                }
            }
            catch (Exception ex) when (onResult is not null && ex is (IOException or UnauthorizedAccessException))
            {
                string detail = ex.Message + (writing ? " Bereits angelegte Dateien und Quelle bitte prüfen." : "");
                result = new ArchiveExecutionEntry(originalSource, destination, "failed", detail);
            }
            if (onResult is not null) await onResult(result);
            processed++;
            if (progress is not null) await progress(processed, null);
        }
        Console.WriteLine(onResult is null ? $"{processed} Dateien verarbeitet." : $"{processed} Dateien geprüft.");
    }

    private static string? ExistingTarget(string destination, string? taxDestination)
    {
        if (File.Exists(destination) || Directory.Exists(destination))
            return $"Zieldatei existiert bereits: {destination}";
        if (taxDestination is not null && (File.Exists(taxDestination) || Directory.Exists(taxDestination)))
            return $"Steuer-Zieldatei existiert bereits: {taxDestination}";
        return null;
    }

    internal static async Task CopyStreamAsync(string source, string destination)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool created = false;
        try
        {
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            created = true;
            await input.CopyToAsync(output);
            await output.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (created)
            {
                try { File.Delete(destination); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Kopieren fehlgeschlagen; die unvollständige Zieldatei konnte nicht entfernt werden: {destination}. {ex.Message} Entfernen: {cleanup.Message}", new AggregateException(ex, cleanup));
                }
            }
            throw;
        }
    }

    internal static string? TaxRelativePath(PlanEntry entry)
    {
        if (entry.TaxYear is < 1000 or > 9999 || (entry.TaxConfirmed == true && entry.TaxYear is null))
            throw new InvalidOperationException("Ein bestätigtes Steuerdokument benötigt ein gültiges vierstelliges Steuerjahr.");
        return entry.TaxConfirmed == true
            ? Path.Combine("Steuererklärung", entry.TaxYear!.Value.ToString(CultureInfo.InvariantCulture), entry.FileName)
            : null;
    }

    internal static string ParseDate(string? date)
    {
        if (string.IsNullOrWhiteSpace(date) || string.Equals(date.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return "Ohne-Datum";
        if (!TryParseDocumentDate(date, out var parsed))
            throw new InvalidOperationException($"Ungültiges Datum in der Modellantwort: {date}");
        return parsed.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }

    private static readonly CultureInfo DateCulture = CreateDateCulture();
    private static readonly string[] DateFormats =
    [
        "d.M.yyyy", "d/M/yyyy", "d-M-yyyy", "yyyy-M-d", "yyyy/M/d", "yyyy.M.d",
        "d.M.yy", "d/M/yy", "d-M-yy", "d. MMMM yyyy"
    ];

    private static CultureInfo CreateDateCulture()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
        culture.DateTimeFormat.Calendar.TwoDigitYearMax = 2049;
        return culture;
    }

    internal static bool TryParseDocumentDate(string date, out DateOnly parsed)
    {
        string candidate = Regex.IsMatch(date, @"[A-Za-zÄä]")
            ? Regex.Replace(date.Trim(), @"\s+", " ")
            : Regex.Replace(date, @"\s+", "");
        return DateOnly.TryParseExact(candidate, DateFormats, DateCulture, DateTimeStyles.None, out parsed);
    }

    internal static string SafeTitle(string value)
    {
        var builder = new StringBuilder();
        foreach (char c in value.Normalize(NormalizationForm.FormC))
            builder.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : ' ');
        string title = Regex.Replace(builder.ToString().Trim(), @"\s+", "-").Trim('-', '_');
        if (title.Length > 80) title = title[..80].TrimEnd('-', '_');
        if (title.Length == 0) throw new InvalidOperationException("Der Dokumenttitel enthält keine gültigen Zeichen.");
        return title;
    }

    internal static bool IsSafeFileName(string name) =>
        name.Length <= 120 && name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
        && name is not "." and not "..";

    internal static void ValidateSource(string input, string output, string source)
    {
        input = LocalPath(input);
        output = LocalOutputPath(output);
        source = LocalPath(source);
        if (!IsWithin(source, input) || IsWithin(source, output)
            || !IsSupportedFile(source))
            throw new InvalidOperationException("Ungültiger Quellpfad im Plan.");
        RejectSymlinks(input, source);
    }

    internal static bool IsWithin(string path, string directory)
    {
        string relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static void RejectSymlinks(string root, string path)
    {
        if (!IsWithin(path, root)) throw new InvalidOperationException("Pfad liegt außerhalb des erlaubten Ordners.");
        string current = root;
        if (File.Exists(current) || Directory.Exists(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Symbolischer Link nicht erlaubt: {current}");
        string relative = Path.GetRelativePath(root, path);
        foreach (string part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Symbolischer Link nicht erlaubt: {current}");
        }
    }

    internal static async Task<string> HashAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var file = File.OpenRead(LocalPath(path));
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
    }
}

internal sealed record PlanDocument(int Version, string Input, string Output, string Model, List<PlanEntry> Entries,
    int MaxPages = 3, int? Limit = null, bool Reanalyze = false, List<SkippedDocument>? SkippedDocuments = null,
    List<string>? Inputs = null, List<string>? AnalysisFiles = null, List<AnalysisFailure>? AnalysisFailures = null,
    List<string>? LimitExcludedFiles = null);
internal sealed record PlanEntry(string Source, string Category, string FileName, string Sha256, string? Date,
    string Reason, int Pages, int AnalyzedPages, string? SuggestedCategory = null, string? SuggestedFileName = null,
    string? DateSource = null, string? CategorySuggestion = null,
    bool? TaxSuggested = null, string? TaxReason = null, bool? TaxConfirmed = null, int? TaxYear = null,
    bool Reviewed = false);
internal sealed record SkippedDocument(string Source, string Sha256, string PlanPath);
internal sealed record AnalysisFailure(string Source, string Message);
internal sealed record ArchiveExecutionEntry(string Source, string Destination, string Status, string Message);
