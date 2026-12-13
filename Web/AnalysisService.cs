using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AnalyseDocs.Web;

public sealed record StartRequest(string Input, string Output, string? PlanPath, string Model, int MaxPages, int? Limit,
    bool Reanalyze = false, string? ExpectedPlanPath = null, string? ExpectedPlanHash = null, bool CheckExpectedPlan = false,
    List<string>? Inputs = null);
public sealed record EditRequest(int Index, string Category, string FileName, bool Remember,
    bool? TaxConfirmed = null, int? TaxYear = null, bool? Reviewed = null);
public sealed record ApplyRequest(bool Move, string? ExpectedPlanPath, string? ExpectedPlanHash, string? Output);
public sealed record LoadRequest(string PlanPath);
public sealed record DeleteRuleRequest(string SuggestedCategory, string SuggestedTitle);
public sealed record DeletePlanRequest(string PlanPath, string? ExpectedPlanPath, string? ExpectedPlanHash);
public sealed record PlanGuardRequest(string? ExpectedPlanPath, string? ExpectedPlanHash);
public sealed record CategoryRequest(string? Name, string? PreviousName);
internal sealed record AnalysisSnapshot(string State, int Total, int Processed, int Failed, int Skipped, string? Current,
    string? LastAttempted, string? ActiveFileName,
    string? Message, string? PlanPath, string? PlanHash, string? Input, IReadOnlyList<string> Inputs, string? Output, string? Model, int MaxPages, int? Limit,
    bool Reanalyze, IReadOnlyList<PlanEntry> Entries, IReadOnlyList<string> Errors,
    IReadOnlyList<SkippedDocument> SkippedDocuments, IReadOnlyList<string>? AnalysisFiles,
    IReadOnlyList<AnalysisFailure> AnalysisFailures, IReadOnlyList<string>? LimitExcludedFiles, IReadOnlyList<string> Categories,
    int ApplyProcessed, int ApplyTotal, string? ApplyCurrent, IReadOnlyList<ArchiveExecutionEntry> ApplyLog);

internal sealed class AnalysisService(LearningStore learning, IHostApplicationLifetime lifetime, ILogger<AnalysisService> logger)
{
    private readonly Func<string, int, IReadOnlyList<string>, IDocumentAnalyzer> analyzerFactory =
        (model, pages, categories) => new DocumentAnalyzer(model, pages, categories);

    internal AnalysisService(LearningStore learning, IHostApplicationLifetime lifetime, ILogger<AnalysisService> logger,
        Func<string, int, IDocumentAnalyzer> analyzerFactory) : this(learning, lifetime, logger)
    {
        this.analyzerFactory = (model, pages, _) => analyzerFactory(model, pages);
    }

    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private PlanDocument? plan;
    private string? planPath;
    private string? planHash;
    private string state = "idle";
    private int total;
    private int processed;
    private string? current;
    private string? lastAttempted;
    private string? message;
    private readonly List<AnalysisFailure> errors = [];
    private readonly List<SkippedDocument> skipped = [];
    private CancellationTokenSource? cancellation;
    private int applyProcessed;
    private int applyTotal;
    private string? applyCurrent;
    private readonly List<ArchiveExecutionEntry> applyLog = [];

    public async Task<AnalysisSnapshot> SnapshotAsync()
    {
        await gate.WaitAsync();
        try { return Snapshot(await CategoryStore.LoadAsync()); }
        finally { gate.Release(); }
    }

    private AnalysisSnapshot Snapshot(IReadOnlyList<string> categories) => new(state, total, processed, errors.Count, skipped.Count, current, lastAttempted,
        Path.GetFileName(current ?? lastAttempted), message,
        planPath, planHash, plan?.Input, plan is null ? [] : ArchivePlan.InputRoots(plan), plan?.Output, plan?.Model, plan?.MaxPages ?? 3, plan?.Limit, plan?.Reanalyze ?? false,
        plan?.Entries.ToArray() ?? [], errors.Select(error => $"{error.Source}: {error.Message}").ToArray(),
        skipped.ToArray(), plan?.AnalysisFiles?.ToArray(), errors.ToArray(), plan?.LimitExcludedFiles?.ToArray(),
        categories, applyProcessed, applyTotal, applyCurrent, applyLog.ToArray());

    public static int Count(string input, string output) => ArchivePlan.FindFiles(input, output).Length;
    public static int Count(IReadOnlyList<string> inputs, string output) => ArchivePlan.FindFiles(inputs, output).Length;

    public async Task StartAsync(StartRequest request)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (request?.CheckExpectedPlan == true) EnsureExpectedPlan(request.ExpectedPlanPath, request.ExpectedPlanHash);
            if (request is null || string.IsNullOrWhiteSpace(request.Input) || string.IsNullOrWhiteSpace(request.Output)
                || string.IsNullOrWhiteSpace(request.Model) || request.MaxPages is < 1 or > 50
                || request.Limit is <= 0)
                throw new ArgumentException("Eingabe, Archiv, Modell und eine Seitenzahl zwischen 1 und 50 sind erforderlich.");
            var requestedInputs = request.Inputs ?? [request.Input];
            if (requestedInputs.Count == 0 || requestedInputs.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Mindestens ein gültiger Eingabeordner ist erforderlich.");
            var inputs = requestedInputs.Select(ArchivePlan.NormalizeInput).Distinct(Paths).ToList();
            string input = inputs[0];
            string output = ArchivePlan.NormalizeInput(request.Output);
            string[] found = ArchivePlan.FindFiles(inputs, output);
            string[] files = found;
            if (request.Limit is int limit) files = files.Take(limit).ToArray();
            if (files.Length == 0) throw new InvalidOperationException("Keine PDF- oder Word-Dateien im Eingabeordner gefunden.");
            List<CorrectionRule> rules = await learning.LoadAsync();
            List<string> categories = await CategoryStore.LoadAsync();
            string path;
            if (string.IsNullOrWhiteSpace(request.PlanPath))
            {
                string directory = Path.Combine(LocalStorage.DataDirectory, "plans");
                LocalStorage.EnsureDirectory(directory);
                path = Path.Combine(directory, $"plan-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            }
            else path = Path.GetFullPath(request.PlanPath);
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Die Plandatei muss die Endung .json haben.");
            var newPlan = new PlanDocument(1, input, output, request.Model.Trim(), [], request.MaxPages, request.Limit,
                request.Reanalyze, [], inputs, files.ToList(), [], found.Skip(files.Length).ToList());
            string hash = await LocalStorage.WriteAsync(path, newPlan, create: true);
            await AnalysisHistory.RegisterPlanAsync(path);
            plan = newPlan;
            applyProcessed = applyTotal = 0;
            applyCurrent = null;
            applyLog.Clear();
            planPath = path;
            planHash = hash;
            lastAttempted = null;
            Begin(files, rules, categories, 0);
        }
        finally { gate.Release(); }
    }

    public async Task LoadAsync(string path)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Plandatei angeben.");
            path = Path.GetFullPath(path);
            var (loaded, hash) = await LocalStorage.ReadWithHashAsync<PlanDocument>(path);
            ValidatePlan(loaded);
            await AnalysisHistory.RegisterPlanAsync(path);
            plan = loaded;
            applyProcessed = applyTotal = 0;
            applyCurrent = null;
            applyLog.Clear();
            planPath = path;
            planHash = hash;
            state = "loaded";
            errors.Clear();
            if (loaded.AnalysisFailures is not null) errors.AddRange(loaded.AnalysisFailures);
            skipped.Clear();
            if (loaded.SkippedDocuments is not null) skipped.AddRange(loaded.SkippedDocuments);
            processed = loaded.Entries.Select(entry => entry.Source).Concat(skipped.Select(item => item.Source))
                .Concat(errors.Select(error => error.Source)).Distinct(Paths).Count();
            total = loaded.AnalysisFiles?.Count ?? processed;
            current = null;
            lastAttempted = null;
            message = "Plan geladen. Bitte alle Vorschläge prüfen.";
        }
        finally { gate.Release(); }
    }

    public async Task DeletePlanAsync(string path, string? expectedPath = null, string? expectedHash = null, bool checkExpected = false)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (checkExpected) EnsureExpectedPlan(expectedPath, expectedHash);
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Plandatei angeben.");
            path = Path.GetFullPath(path);
            string directory = Path.GetFullPath(Path.Combine(LocalStorage.DataDirectory, "plans"));
            string name = Path.GetFileName(path);
            if (!Paths.Equals(Path.GetDirectoryName(path), directory)
                || !name.StartsWith("plan-", StringComparison.Ordinal)
                || !name.EndsWith(".json", StringComparison.Ordinal))
                throw new ArgumentException("Nur automatisch gespeicherte Pläne können hier gelöscht werden.");
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidOperationException("Symbolische Links und Ordner können nicht als Plan gelöscht werden.");
            bool loaded = planPath is not null && Paths.Equals(planPath, path);
            if (loaded) await EnsurePlanUnchangedAsync();
            File.Delete(path);
            if (loaded)
            {
                plan = null;
                planPath = null;
                planHash = null;
                state = "idle";
                total = processed = 0;
                applyProcessed = applyTotal = 0;
                applyCurrent = null;
                applyLog.Clear();
                current = lastAttempted = null;
                errors.Clear();
                skipped.Clear();
            }
            message = "Plan gelöscht. Dokumente und Archivdateien bleiben erhalten.";
            try { AnalysisHistory.UnregisterPlan(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Der Plan wurde gelöscht, sein Planverweis konnte aber nicht entfernt werden.", ex);
            }
        }
        finally { gate.Release(); }
    }

    public async Task ResumeAsync()
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            PlanDocument existing = plan ?? throw new InvalidOperationException("Kein Plan geladen.");
            await EnsurePlanUnchangedAsync();
            ValidatePlan(existing);
            string[] found = ArchivePlan.FindFiles(ArchivePlan.InputRoots(existing), existing.Output);
            string[] files = found;
            if (existing.Limit is int limit) files = files.Take(limit).ToArray();
            var all = new HashSet<string>(files, Paths);
            var completed = new HashSet<string>(existing.Entries.Select(e => e.Source), Paths);
            if (completed.Any(source => !all.Contains(source)))
                throw new InvalidOperationException("Mindestens eine Quelldatei im Plan fehlt oder liegt nicht mehr im Eingabeordner.");
            List<CorrectionRule> rules = await learning.LoadAsync();
            List<string> categories = await CategoryStore.LoadAsync();
            existing = existing with
            {
                SkippedDocuments = [],
                AnalysisFiles = files.ToList(),
                AnalysisFailures = existing.AnalysisFailures?.Where(error => all.Contains(error.Source)).ToList() ?? [],
                LimitExcludedFiles = found.Skip(files.Length).ToList()
            };
            planHash = await LocalStorage.WriteAsync(planPath!, existing);
            plan = existing;
            Begin(files, rules, categories, 0);
        }
        finally { gate.Release(); }
    }

    private void Begin(string[] files, IReadOnlyList<CorrectionRule> rules, IReadOnlyList<string> categories, int completed)
    {
        applyProcessed = applyTotal = 0;
        applyCurrent = null;
        applyLog.Clear();
        cancellation?.Dispose();
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        state = "running";
        processed = completed;
        total = completed + files.Length;
        errors.Clear();
        if (plan?.AnalysisFailures is not null) errors.AddRange(plan.AnalysisFailures);
        skipped.Clear();
        current = null;
        message = "Analyse läuft. Jeder fertige Vorschlag wird sofort gespeichert.";
        _ = Task.Run(() => RunAsync(files, rules, categories, cancellation.Token));
    }

    public async Task CancelAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (state is not ("running" or "cancelling"))
                throw new InvalidOperationException("Es läuft keine Analyse.");
            state = "cancelling";
            message = "Analyse wird abgebrochen; gespeicherte Ergebnisse bleiben erhalten.";
            cancellation!.Cancel();
        }
        finally { gate.Release(); }
    }

    private async Task RunAsync(string[] files, IReadOnlyList<CorrectionRule> rules, IReadOnlyList<string> categories, CancellationToken token)
    {
        try
        {
            PlanDocument active = plan!;
            var destinations = new HashSet<string>(active.Entries.Select(e => Path.Combine(e.Category, e.FileName)), Paths);
            var history = active.Reanalyze ? new AnalysisHistory() : await AnalysisHistory.LoadAsync(planPath, token);
            using var analyzer = analyzerFactory(active.Model, active.MaxPages, categories);
            bool modelChecked = false;
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                await gate.WaitAsync();
                try { current = file; lastAttempted = file; }
                finally { gate.Release(); }
                int existingIndex = active.Entries.FindIndex(e => Paths.Equals(e.Source, file));
                PlanEntry? old = existingIndex < 0 ? null : active.Entries[existingIndex];
                string hash;
                try
                {
                    hash = await ArchivePlan.HashAsync(file, token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Datei konnte nicht geprüft werden");
                    await gate.WaitAsync();
                    try { active = await RecordFailureAsync(active, file, ex.Message); processed++; }
                    finally { gate.Release(); }
                    continue;
                }
                if (old is not null && string.Equals(hash, old.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    history.Add(old, planPath!);
                    await gate.WaitAsync();
                    try { active = await ClearFailureAsync(active, file); processed++; }
                    finally { gate.Release(); }
                    continue;
                }
                string? previousPlan = old is null && !active.Reanalyze ? history.Find(file, hash) : null;
                if (previousPlan is not null)
                {
                    await gate.WaitAsync();
                    try
                    {
                        await EnsurePlanUnchangedAsync();
                        var item = new SkippedDocument(file, hash, previousPlan);
                        if (active.SkippedDocuments is null)
                        {
                            active = active with { SkippedDocuments = [] };
                            plan = active;
                        }
                        active.SkippedDocuments!.Add(item);
                        var updated = WithoutFailure(active, file);
                        try { planHash = await LocalStorage.WriteAsync(planPath!, updated); }
                        catch { active.SkippedDocuments.RemoveAt(active.SkippedDocuments.Count - 1); throw; }
                        active = plan = updated;
                        errors.RemoveAll(error => Paths.Equals(error.Source, file));
                        skipped.Add(item);
                        processed++;
                    }
                    finally { gate.Release(); }
                    continue;
                }
                if (!modelChecked) { await analyzer.CheckModelAsync(token); modelChecked = true; }
                PlanEntry entry;
                try
                {
                    if (old is not null) destinations.Remove(Path.Combine(old.Category, old.FileName));
                    entry = await ArchivePlan.AnalyzeOneAsync(file, ArchivePlan.SourceRoot(ArchivePlan.InputRoots(active), file), active.Output, analyzer,
                        destinations, result => LearningStore.Apply(result, rules, categories), token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or HttpRequestException or JsonException or ArgumentException)
                {
                    if (old is not null) destinations.Add(Path.Combine(old.Category, old.FileName));
                    logger.LogWarning(ex, "Datei konnte nicht analysiert werden");
                    await gate.WaitAsync();
                    try
                    {
                        active = await RecordFailureAsync(active, file, ex.Message);
                        processed++;
                    }
                    finally { gate.Release(); }
                    continue;
                }
                await gate.WaitAsync();
                try
                {
                    await EnsurePlanUnchangedAsync();
                    if (old is null) active.Entries.Add(entry);
                    else active.Entries[existingIndex] = entry;
                    var updated = WithoutFailure(active, file);
                    try { planHash = await LocalStorage.WriteAsync(planPath!, updated); }
                    catch
                    {
                        if (old is null) active.Entries.RemoveAt(active.Entries.Count - 1);
                        else active.Entries[existingIndex] = old;
                        throw;
                    }
                    active = plan = updated;
                    errors.RemoveAll(error => Paths.Equals(error.Source, file));
                    history.Add(entry, planPath!);
                    processed++;
                }
                finally { gate.Release(); }
            }
            await FinishAsync("completed", errors.Count == 0
                ? (skipped.Count > 0 ? "Analyse abgeschlossen. Bereits analysierte Dateien wurden übersprungen; ihre Vorschläge bleiben im ursprünglichen Plan." : "Analyse abgeschlossen. Bitte den Plan prüfen.")
                : "Analyse abgeschlossen; einzelne Dateien konnten nicht verarbeitet werden.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await FinishAsync("cancelled", "Analyse abgebrochen. Bereits gespeicherte Vorschläge bleiben im Plan.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Analyse wurde abgebrochen");
            await FinishAsync("error", $"Analyse fehlgeschlagen: {ex.Message}");
        }
    }

    private static PlanDocument WithoutFailure(PlanDocument active, string file) =>
        active with { AnalysisFailures = active.AnalysisFailures?.Where(error => !Paths.Equals(error.Source, file)).ToList() };

    private async Task<PlanDocument> ClearFailureAsync(PlanDocument active, string file)
    {
        if (!errors.Any(error => Paths.Equals(error.Source, file))) return active;
        await EnsurePlanUnchangedAsync();
        PlanDocument updated = WithoutFailure(active, file);
        planHash = await LocalStorage.WriteAsync(planPath!, updated);
        errors.RemoveAll(error => Paths.Equals(error.Source, file));
        return plan = updated;
    }

    private async Task<PlanDocument> RecordFailureAsync(PlanDocument active, string file, string message)
    {
        await EnsurePlanUnchangedAsync();
        var failures = (active.AnalysisFailures ?? []).Where(error => !Paths.Equals(error.Source, file)).ToList();
        failures.Add(new AnalysisFailure(file, message));
        PlanDocument updated = active with { AnalysisFailures = failures };
        planHash = await LocalStorage.WriteAsync(planPath!, updated);
        errors.RemoveAll(error => Paths.Equals(error.Source, file));
        errors.Add(failures[^1]);
        return plan = updated;
    }

    private async Task FinishAsync(string result, string details)
    {
        await gate.WaitAsync();
        try { state = result; current = null; message = details; }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(EditRequest request)
    {
        await gate.WaitAsync();
        try
        {
            EnsureEditable();
            PlanDocument active = plan!;
            string output = ArchivePlan.LocalOutputPath(active.Output);
            await EnsurePlanUnchangedAsync();
            if (request is null || request.Index < 0 || request.Index >= active.Entries.Count
                || !CategoryStore.IsSafeName(request.Category)
                || string.IsNullOrWhiteSpace(request.FileName)
                || Path.GetFileName(request.FileName) != request.FileName
                || !ArchivePlan.MatchesSourceExtension(active.Entries[request.Index].Source, request.FileName)
                || !ArchivePlan.IsSafeFileName(request.FileName))
                throw new ArgumentException("Kategorie oder Dateiname ist ungültig. Die Dateiendung muss dem Original entsprechen; erlaubt sind Buchstaben, Zahlen, Punkt, Unterstrich und Bindestrich.");
            PlanEntry old = active.Entries[request.Index];
            List<string> categories = await CategoryStore.LoadAsync();
            if (request.Category != old.Category && !categories.Contains(request.Category, StringComparer.Ordinal))
                throw new ArgumentException("Diese Kategorie ist nicht mehr in der Kategorienliste vorhanden.");
            if (active.Entries.Where((_, i) => i != request.Index).Any(e =>
                Paths.Equals(Path.Combine(e.Category, e.FileName), Path.Combine(request.Category, request.FileName))))
                throw new IOException("Dieses Ziel wird im Plan bereits verwendet.");
            string destination = Path.Combine(output, request.Category, request.FileName);
            bool destinationExists = File.Exists(destination) || Directory.Exists(destination);
            if (destinationExists && !Paths.Equals(Path.Combine(old.Category, old.FileName),
                    Path.Combine(request.Category, request.FileName)))
                throw new IOException("Das gewählte Ziel existiert bereits.");
            string? date = null;
            if (request.FileName.Length >= 9 && request.FileName[8] == '-'
                && DateOnly.TryParseExact(request.FileName[..8], "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateOnly parsed))
                date = parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            PlanEntry updated = old with
            {
                Category = request.Category,
                FileName = request.FileName,
                Date = date,
                DateSource = date == old.Date ? old.DateSource : null,
                CategorySuggestion = request.Category == old.Category ? old.CategorySuggestion : null,
                TaxConfirmed = request.TaxConfirmed,
                TaxYear = request.TaxConfirmed == true ? request.TaxYear : null,
                Reviewed = request.Reviewed ?? old.Reviewed,
                SuggestedCategory = old.SuggestedCategory ?? old.Category,
                SuggestedFileName = old.SuggestedFileName ?? old.FileName
            };
            string? taxTarget = ArchivePlan.TaxRelativePath(updated);
            bool taxDestinationExists = false;
            if (taxTarget is not null)
            {
                if (active.Entries.Where((_, i) => i != request.Index)
                    .Any(e => Paths.Equals(ArchivePlan.TaxRelativePath(e), taxTarget)))
                    throw new IOException("Dieses Steuerziel wird im Plan bereits verwendet.");
                string taxDestination = Path.Combine(output, taxTarget);
                taxDestinationExists = File.Exists(taxDestination) || Directory.Exists(taxDestination);
                if (taxDestinationExists && !Paths.Equals(ArchivePlan.TaxRelativePath(old), taxTarget))
                    throw new IOException("Das gewählte Steuerziel existiert bereits.");
            }
            if (request.Remember) LearningStore.ValidateRule(updated, request.Category, request.FileName);
            active.Entries[request.Index] = updated;
            try { planHash = await LocalStorage.WriteAsync(planPath!, active); }
            catch { active.Entries[request.Index] = old; throw; }
            if (request.Remember)
            {
                try { await learning.RememberAsync(updated, request.Category, request.FileName); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                {
                    throw new InvalidOperationException($"Plan gespeichert, aber die Regel konnte nicht gespeichert werden: {ex.Message}", ex);
                }
            }
            message = request.Remember ? "Änderung und Zuordnungsregel gespeichert." : "Änderung im Plan gespeichert.";
            if (destinationExists || taxDestinationExists)
            {
                string existingTargets = destinationExists && taxDestinationExists ? "Archiv- und Steuerziel existieren"
                    : destinationExists ? "Das Archivziel existiert" : "Das Steuerziel existiert";
                message += $" {existingTargets} bereits. Bei unverändertem Ziel wird das Dokument bei der Ausführung übersprungen.";
            }
        }
        finally { gate.Release(); }
    }

    public async Task FillMissingDatesAsync(string? expectedPath = null, string? expectedHash = null, bool checkExpected = false)
    {
        await gate.WaitAsync();
        try
        {
            EnsureEditable();
            if (checkExpected) EnsureExpectedPlan(expectedPath, expectedHash);
            await EnsurePlanUnchangedAsync();
            PlanDocument active = plan!;
            ValidatePlan(active);
            string output = ArchivePlan.LocalOutputPath(active.Output);
            var updated = active.Entries.ToList();
            var destinations = new HashSet<string>(active.Entries.Select(e => Path.Combine(e.Category, e.FileName)), Paths);
            int changed = 0;
            int unavailable = 0;
            for (int i = 0; i < updated.Count; i++)
            {
                PlanEntry entry = updated[i];
                if (!string.IsNullOrWhiteSpace(entry.Date) || !entry.FileName.StartsWith("Ohne-Datum-", StringComparison.OrdinalIgnoreCase))
                    continue;
                ArchivePlan.ValidateSource(ArchivePlan.SourceRoot(ArchivePlan.InputRoots(active), entry.Source), active.Output, entry.Source);
                if (await ArchivePlan.HashAsync(entry.Source) != entry.Sha256)
                    throw new IOException($"Quelldatei hat sich seit der Analyse verändert: {entry.Source}");
                ArchivePlan.FallbackDate? fallback = ArchivePlan.FindFallbackDate(ArchivePlan.LocalPath(entry.Source));
                if (await ArchivePlan.HashAsync(entry.Source) != entry.Sha256)
                    throw new IOException($"Quelldatei hat sich während der Datumsprüfung verändert: {entry.Source}");
                if (fallback is null) { unavailable++; continue; }
                destinations.Remove(Path.Combine(entry.Category, entry.FileName));
                string stem = fallback.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
                    + Path.GetFileNameWithoutExtension(entry.FileName)["Ohne-Datum".Length..];
                string extension = Path.GetExtension(entry.FileName);
                string name = stem + extension;
                int suffix = 2;
                while (destinations.Contains(Path.Combine(entry.Category, name))
                    || File.Exists(Path.Combine(output, entry.Category, name))
                    || Directory.Exists(Path.Combine(output, entry.Category, name)))
                    name = $"{stem}-{suffix++}{extension}";
                if (!ArchivePlan.IsSafeFileName(name))
                    throw new InvalidOperationException($"Der neue Dateiname ist zu lang: {name}");
                destinations.Add(Path.Combine(entry.Category, name));
                updated[i] = entry with
                {
                    FileName = name,
                    Date = fallback.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateSource = fallback.Source,
                    Reviewed = false
                };
                string? taxTarget = ArchivePlan.TaxRelativePath(updated[i]);
                if (taxTarget is not null && (File.Exists(Path.Combine(output, taxTarget))
                    || Directory.Exists(Path.Combine(output, taxTarget))))
                    throw new IOException("Das gewählte Steuerziel existiert bereits.");
                changed++;
            }
            if (changed > 0)
            {
                await EnsurePlanUnchangedAsync();
                PlanDocument result = active with { Entries = updated };
                ValidatePlan(result);
                planHash = await LocalStorage.WriteAsync(planPath!, result);
                plan = result;
            }
            message = changed == 0 ? "Keine Ersatzdaten ergänzt."
                : $"{changed} {(changed == 1 ? "Ersatzdatum" : "Ersatzdaten")} ergänzt. Bitte prüfen: Es sind keine belegten Dokumentdaten.";
            if (unavailable > 0) message += $" Für {unavailable} {(unavailable == 1 ? "Dokument wurde" : "Dokumente wurden")} keine plausiblen Ersatzdaten gefunden.";
        }
        finally { gate.Release(); }
    }

    public async Task ApplyAsync(bool move, string? expectedPath = null, string? expectedHash = null, bool checkExpected = false,
        string? output = null)
    {
        PlanDocument active;
        await gate.WaitAsync();
        try
        {
            EnsureEditable();
            if (checkExpected) EnsureExpectedPlan(expectedPath, expectedHash);
            await EnsurePlanUnchangedAsync();
            active = plan!;
            if (output is not null)
            {
                if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("Bitte einen Archivordner angeben.");
                active = active with { Output = ArchivePlan.NormalizeInput(output.Trim()) };
            }
            ValidatePlan(active);
            if (active.Entries.Count == 0) throw new InvalidOperationException("Der Plan enthält keine Dokumente.");
            if (!string.Equals(active.Output, plan!.Output, StringComparison.Ordinal))
            {
                planHash = await LocalStorage.WriteAsync(planPath!, active);
                plan = active;
            }
            applyProcessed = 0;
            applyTotal = active.Entries.Count;
            applyCurrent = null;
            applyLog.Clear();
            state = "applying";
            message = "Quelldateien und Ziele werden geprüft.";
        }
        finally { gate.Release(); }
        try
        {
            await ArchivePlan.ApplyAsync(active, move,
                async (count, source) =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        applyProcessed = count;
                        applyCurrent = source;
                        message = source is null ? "Dokument geprüft." : (move ? "Dokument wird verschoben." : "Dokument wird kopiert.");
                    }
                    finally { gate.Release(); }
                },
                async result =>
                {
                    await gate.WaitAsync();
                    try { applyLog.Add(result); }
                    finally { gate.Release(); }
                    if (result.Status != "success")
                        logger.LogWarning("Archivierung: {Source}: {Message}", result.Source, result.Message);
                });
            await gate.WaitAsync();
            try
            {
                int succeeded = applyLog.Count(entry => entry.Status == "success");
                int skippedCount = applyLog.Count(entry => entry.Status == "skipped");
                int failedCount = applyLog.Count(entry => entry.Status == "failed");
                state = skippedCount + failedCount == 0 ? "applied" : "apply-partial";
                applyCurrent = null;
                message = $"{succeeded} archiviert, {skippedCount} übersprungen, {failedCount} fehlgeschlagen.";
            }
            finally { gate.Release(); }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Plan konnte nicht vollständig ausgeführt werden");
            await gate.WaitAsync();
            try
            {
                applyLog.Add(new ArchiveExecutionEntry(applyCurrent ?? "", "", "failed",
                    $"Ausführung abgebrochen. Bereits verarbeitete Dateien prüfen: {ex.Message}"));
                state = "apply-error";
                message = "Ausführung abgebrochen. Details stehen im Protokoll.";
                applyCurrent = null;
            }
            finally { gate.Release(); }
            throw;
        }
    }

    public async Task<string> SourceAsync(int index)
    {
        await gate.WaitAsync();
        try
        {
            if (plan is null || index < 0 || index >= plan.Entries.Count) throw new ArgumentException("Dokument nicht gefunden.");
            string source = ArchivePlan.LocalPath(plan.Entries[index].Source);
            ArchivePlan.ValidateSource(ArchivePlan.SourceRoot(ArchivePlan.InputRoots(plan), source), plan.Output, source);
            if (!File.Exists(source)) throw new FileNotFoundException("Quelldatei nicht gefunden.", source);
            return source;
        }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<CorrectionRule>> RulesAsync()
    {
        await gate.WaitAsync();
        try { return await learning.LoadAsync(); }
        finally { gate.Release(); }
    }

    public async Task SaveCategoryAsync(CategoryRequest request)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (request is null) throw new ArgumentException("Kategoriename angeben.");
            if (request.PreviousName is null) await CategoryStore.AddAsync(request.Name);
            else await CategoryStore.RenameAsync(request.PreviousName, request.Name);
            message = request.PreviousName is null ? "Kategorie hinzugefügt." : "Kategorie in der Liste umbenannt.";
        }
        finally { gate.Release(); }
    }

    public async Task DeleteCategoryAsync(CategoryRequest request)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (request is null) throw new ArgumentException("Kategoriename angeben.");
            await CategoryStore.DeleteAsync(request.Name);
            message = "Kategorie aus der Liste entfernt.";
        }
        finally { gate.Release(); }
    }

    public async Task DeleteRuleAsync(DeleteRuleRequest request)
    {
        await gate.WaitAsync();
        try
        {
            EnsureNotBusy();
            if (request is null || string.IsNullOrWhiteSpace(request.SuggestedCategory) || string.IsNullOrWhiteSpace(request.SuggestedTitle))
                throw new ArgumentException("Ungültige Regel.");
            await learning.DeleteAsync(request.SuggestedCategory, request.SuggestedTitle);
        }
        finally { gate.Release(); }
    }

    private void EnsureNotBusy()
    {
        if (state is "running" or "cancelling" or "applying")
            throw new InvalidOperationException("Es läuft bereits ein Vorgang.");
    }

    private async Task EnsurePlanUnchangedAsync()
    {
        if (planPath is null || planHash is null || await ArchivePlan.HashAsync(planPath) != planHash)
            throw new InvalidOperationException("Die Plandatei wurde außerhalb der WebApp geändert. Bitte den Plan erneut laden.");
    }

    private void EnsureExpectedPlan(string? expectedPath, string? expectedHash)
    {
        if (!Paths.Equals(planPath, expectedPath) || !string.Equals(planHash, expectedHash, StringComparison.Ordinal))
            throw new InvalidOperationException("Der Plan hat sich geändert. Bitte erneut prüfen.");
    }

    private void EnsureEditable()
    {
        EnsureNotBusy();
        if (plan is null || planPath is null) throw new InvalidOperationException("Kein Plan geladen.");
        if (state == "applied") throw new InvalidOperationException("Dieser Plan wurde bereits ausgeführt.");
    }

    private static void ValidatePlan(PlanDocument value)
    {
        if (value.Version != 1 || string.IsNullOrWhiteSpace(value.Input) || string.IsNullOrWhiteSpace(value.Output)
            || string.IsNullOrWhiteSpace(value.Model) || value.MaxPages < 1 || value.Limit is <= 0 || value.Entries is null)
            throw new InvalidOperationException("Ungültiger oder nicht unterstützter Plan.");
        if (value.SkippedDocuments?.Any(s => s is null || string.IsNullOrWhiteSpace(s.Source)
            || string.IsNullOrWhiteSpace(s.PlanPath) || s.Sha256 is null || s.Sha256.Length != 64
            || !s.Sha256.All(Uri.IsHexDigit)) == true)
            throw new InvalidOperationException("Der Plan enthält ungültige Angaben zu übersprungenen Dateien.");
        if (value.AnalysisFiles?.Any(string.IsNullOrWhiteSpace) == true
            || (value.AnalysisFiles is not null && value.AnalysisFiles.Distinct(Paths).Count() != value.AnalysisFiles.Count)
            || value.LimitExcludedFiles?.Any(string.IsNullOrWhiteSpace) == true
            || (value.LimitExcludedFiles is not null && value.LimitExcludedFiles.Distinct(Paths).Count() != value.LimitExcludedFiles.Count)
            || value.AnalysisFailures?.Any(error => error is null || string.IsNullOrWhiteSpace(error.Source)
                || string.IsNullOrWhiteSpace(error.Message)) == true
            || (value.AnalysisFailures is not null
                && value.AnalysisFailures.Select(error => error.Source).Distinct(Paths).Count() != value.AnalysisFailures.Count))
            throw new InvalidOperationException("Der Plan enthält ungültige Angaben zum Analyseprotokoll.");
        var inputs = ArchivePlan.InputRoots(value);
        var destinations = new HashSet<string>(Paths);
        var sources = new HashSet<string>(Paths);
        foreach (PlanEntry entry in value.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Source) || string.IsNullOrWhiteSpace(entry.Sha256)
                || !CategoryStore.IsSafeName(entry.Category)
                || (entry.CategorySuggestion is not null && !CategoryStore.IsSafeName(entry.CategorySuggestion))
                || string.IsNullOrWhiteSpace(entry.FileName) || Path.GetFileName(entry.FileName) != entry.FileName
                || !ArchivePlan.MatchesSourceExtension(entry.Source, entry.FileName)
                || !ArchivePlan.IsSafeFileName(entry.FileName)
                || !sources.Add(entry.Source) || !destinations.Add(Path.Combine(entry.Category, entry.FileName)))
                throw new InvalidOperationException("Der Plan enthält ungültige oder doppelte Einträge.");
            string? taxTarget = ArchivePlan.TaxRelativePath(entry);
            if (taxTarget is not null && !destinations.Add(taxTarget))
                throw new InvalidOperationException("Der Plan enthält doppelte Steuerziele.");
            ArchivePlan.ValidateSource(ArchivePlan.SourceRoot(inputs, entry.Source), value.Output, entry.Source);
        }
    }
}
