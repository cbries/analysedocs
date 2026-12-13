using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using Microsoft.Extensions.Logging;

namespace AnalyseDocs.Web;

public sealed record PhotoPreviewRequest(List<string>? Inputs, string? Output);
public sealed record PhotoApplyRequest(string? PlanId, bool Move);
internal sealed record PhotoEntry(string Source, string Destination, string Date, string DateSource, long Length, DateTime LastWriteTimeUtc, string? Warning);
internal sealed record PhotoLog(string Source, string Destination, string Status, string Message);
internal sealed record PhotoSnapshot(string State, string? PlanId, IReadOnlyList<string> Inputs, string? Output,
    IReadOnlyList<PhotoEntry> Entries, IReadOnlyList<PhotoLog> Log, int Processed, int? Total, string? Message,
    int PhotoCount, int VideoCount, int IgnoredCount, string? CurrentSource);

internal sealed class PhotoService(ILogger<PhotoService> logger)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".webp", ".gif", ".bmp", ".heic", ".heif", ".avif",
          ".dng", ".arw", ".cr2", ".cr3", ".nef", ".nrw", ".orf", ".rw2", ".raf", ".pef", ".srw" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".3gp", ".3g2", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg",
          ".mts", ".m2ts", ".ogv" };
    private readonly SemaphoreSlim gate = new(1, 1);
    private string state = "idle";
    private string? planId;
    private string[] inputs = [];
    private string? output;
    private List<PhotoEntry> entries = [];
    private List<PhotoLog> log = [];
    private int processed;
    private int? total;
    private string? message;
    private int photoCount;
    private int videoCount;
    private int ignoredCount;
    private string? currentSource;
    private CancellationTokenSource? previewCancellation;

    internal static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    internal static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path)) || IsVideo(path);

    private PhotoSnapshot Snapshot() => new(state, planId, inputs.ToArray(), output, entries.ToArray(), log.ToArray(),
        processed, total, message, photoCount, videoCount, ignoredCount, currentSource);

    public async Task<PhotoSnapshot> SnapshotAsync()
    {
        await gate.WaitAsync();
        try { return Snapshot(); }
        finally { gate.Release(); }
    }

    public async Task<PhotoSnapshot> PreviewAsync(PhotoPreviewRequest request)
    {
        await gate.WaitAsync();
        try
        {
            if (state is "applying" or "previewing") throw new InvalidOperationException("Eine Medienverarbeitung läuft bereits.");
            if (request?.Inputs is not { Count: > 0 } || request.Inputs.Any(string.IsNullOrWhiteSpace)
                || string.IsNullOrWhiteSpace(request.Output))
                throw new ArgumentException("Bitte mindestens einen Medienordner und einen Zielordner angeben.");
            string[] requested = request.Inputs.Select(ArchivePlan.NormalizeInput).Distinct(Paths).ToArray();
            string target = ArchivePlan.NormalizeInput(request.Output);
            state = "previewing";
            planId = null;
            inputs = requested;
            output = target;
            entries = [];
            log = [];
            processed = 0;
            total = null;
            photoCount = videoCount = ignoredCount = 0;
            currentSource = null;
            message = "Medienordner werden durchsucht …";
            previewCancellation = new CancellationTokenSource();
            CancellationTokenSource cancellation = previewCancellation;
            _ = Task.Run(() => PrepareAsync(requested, target, cancellation));
            return Snapshot();
        }
        finally { gate.Release(); }
    }

    public async Task<PhotoSnapshot> CancelPreviewAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (state != "previewing" || previewCancellation is null)
                throw new InvalidOperationException("Es läuft keine Medienvorschau.");
            previewCancellation.Cancel();
            message = "Abbruch angefordert; laufender Dateizugriff wird beendet …";
            return Snapshot();
        }
        finally { gate.Release(); }
    }

    private async Task PrepareAsync(string[] requested, string target, CancellationTokenSource cancellation)
    {
        CancellationToken cancellationToken = cancellation.Token;
        try
        {
            string localTarget = ArchivePlan.LocalPath(target);
            if (!System.IO.Directory.Exists(localTarget))
                throw new DirectoryNotFoundException("Der Zielordner existiert nicht.");
            ArchivePlan.RejectSymlinks(localTarget, localTarget);
            string[] roots = requested.Select(ArchivePlan.LocalPath).ToArray();
            foreach (string root in roots)
            {
                if (!System.IO.Directory.Exists(root)) throw new DirectoryNotFoundException($"Medienordner nicht gefunden: {root}");
                if (ArchivePlan.IsWithin(root, localTarget) || ArchivePlan.IsWithin(localTarget, root))
                    throw new InvalidOperationException("Medien- und Zielordner dürfen sich nicht überschneiden.");
                ArchivePlan.RejectSymlinks(root, root);
            }

            var found = new Dictionary<string, string>(Paths);
            var ignored = new HashSet<string>(Paths);
            int photos = 0, videos = 0;
            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i], original = requested[i];
                foreach (string file in System.IO.Directory.EnumerateFiles(root, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
                }))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool video = IsVideo(file);
                    if (!IsSupported(file))
                    {
                        ignored.Add(file);
                        continue;
                    }
                    if (found.TryAdd(file, SmbPaths.IsSmb(original) ? SmbPaths.Child(original, Path.GetRelativePath(root, file)) : file))
                    {
                        if (video) videos++; else photos++;
                        await gate.WaitAsync();
                        try
                        {
                            photoCount = photos;
                            videoCount = videos;
                            ignoredCount = ignored.Count;
                            message = $"Bestand wird ermittelt: {photos} Fotos, {videos} Videos gefunden …";
                        }
                        finally { gate.Release(); }
                    }
                }
            }
            await gate.WaitAsync();
            try { total = found.Count; ignoredCount = ignored.Count; message = $"0 von {total} Medien geprüft …"; }
            finally { gate.Release(); }
            if (found.Count == 0) throw new InvalidOperationException("Keine unterstützten Fotos oder Videos gefunden.");
            var result = new List<PhotoEntry>();
            var failures = new List<PhotoLog>();
            foreach (var (local, source) in found.OrderBy(pair => pair.Key, Paths))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await gate.WaitAsync();
                try { currentSource = source; }
                finally { gate.Release(); }
                try
                {
                    string root = roots.First(item => ArchivePlan.IsWithin(local, item));
                    ArchivePlan.RejectSymlinks(root, local);
                    var info = new FileInfo(local);
                    long length = info.Length;
                    DateTime modified = info.LastWriteTimeUtc;
                    var (date, dateSource, warning) = ReadDate(local, root);
                    info.Refresh();
                    if (!info.Exists || info.Length != length || info.LastWriteTimeUtc != modified)
                        throw new IOException("Quelldatei wurde während der Vorschau verändert.");
                    string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string name = Path.GetFileName(local);
                    string relative = Path.Combine(day, name);
                    string destination = SmbPaths.IsSmb(target) ? SmbPaths.Child(target, relative) : Path.Combine(target, relative);
                    result.Add(new PhotoEntry(source, destination, day, dateSource, length, modified, warning));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    failures.Add(new PhotoLog(source, "", "failed", ex.Message));
                }
                cancellationToken.ThrowIfCancellationRequested();
                await gate.WaitAsync();
                try
                {
                    processed++;
                    message = $"{processed} von {total} Medien geprüft …";
                }
                finally { gate.Release(); }
            }
            await gate.WaitAsync();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries = result.OrderBy(entry => entry.Date, StringComparer.Ordinal).ThenBy(entry => entry.Source, Paths).ToList();
                log = failures;
                processed = 0;
                total = entries.Count;
                planId = Guid.NewGuid().ToString("N");
                state = "ready";
                currentSource = null;
                message = $"{result.Count} Medien vorbereitet, {failures.Count} nicht lesbar.";
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await gate.WaitAsync();
            try { state = "cancelled"; message = "Medienvorschau abgebrochen. Es wurden keine Dateien verändert."; }
            finally { gate.Release(); }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fotovorschau wurde abgebrochen");
            await gate.WaitAsync();
            try { state = "error"; message = "Medienvorschau fehlgeschlagen: " + ex.Message; }
            finally { gate.Release(); }
        }
        finally
        {
            await gate.WaitAsync();
            try
            {
                currentSource = null;
                if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null;
                cancellation.Dispose();
            }
            finally { gate.Release(); }
        }
    }

    internal static (DateOnly Date, string Source, string? Warning) ReadDate(string file, string? inputRoot = null)
    {
        string? warning = null;
        bool isVideo = VideoExtensions.Contains(Path.GetExtension(file));
        if (isVideo)
        {
            IReadOnlyList<MetadataExtractor.Directory> directories = [];
            try { directories = ImageMetadataReader.ReadMetadata(file); }
            catch (ImageProcessingException ex) { warning = "Videometadaten konnten nicht gelesen werden: " + ex.Message; }

            var quickTime = directories.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault();
            DateTime? recorded = quickTime?.GetObject(QuickTimeMetadataHeaderDirectory.TagCreationDate) switch
            {
                DateTimeOffset value => value.DateTime,
                DateTime value => value,
                _ => null
            };
            if (recorded is not null && IsUsableMediaDate(DateOnly.FromDateTime(recorded.Value)))
                return (DateOnly.FromDateTime(recorded.Value), "Aufnahmedatum (Video-Metadaten)", warning);

            if (TryWhatsAppFilenameDate(file, out DateOnly whatsappDate))
                return (whatsappDate, "Datum im WhatsApp-Dateinamen", warning);

            var movie = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
            if (movie?.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out DateTime created) == true
                && IsUsableMediaDate(DateOnly.FromDateTime(created)))
                return (DateOnly.FromDateTime(created), "Erstellungsdatum (Video-Container)",
                    warning ?? "Containerdatum kann vom tatsächlichen Aufnahmedatum abweichen.");

            if (inputRoot is not null && TryDatedParentFolder(file, inputRoot, out DateOnly folderDate))
                return (folderDate, "Datum im Ordnernamen",
                    "Ordnerdatum kann das Sicherungsdatum statt des tatsächlichen Aufnahmedatums sein.");

            if (directories.Any(directory => directory.HasError))
                warning ??= "Videometadaten unvollständig oder fehlerhaft; Ersatzdatum verwendet.";
        }
        if (!isVideo)
        {
            try
            {
                var directories = ImageMetadataReader.ReadMetadata(file);
                var exif = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
                if (exif is not null)
                {
                    foreach (var (tag, label) in new[] {
                        (ExifDirectoryBase.TagDateTimeOriginal, "Aufnahmedatum (EXIF)"),
                        (ExifDirectoryBase.TagDateTimeDigitized, "Digitalisierungsdatum (EXIF)")
                    })
                    {
                        string? value = exif.GetString(tag);
                        if (DateTime.TryParseExact(value, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out DateTime parsed) && DateOnly.FromDateTime(parsed) <= DateOnly.FromDateTime(DateTime.Now))
                            return (DateOnly.FromDateTime(parsed), label, tag == ExifDirectoryBase.TagDateTimeDigitized
                                ? "Das Digitalisierungsdatum kann vom Aufnahmedatum abweichen." : null);
                    }
                }
                if (directories.Any(directory => directory.HasError))
                    warning = "Metadaten unvollständig oder fehlerhaft; Ersatzdatum verwendet.";
            }
            catch (ImageProcessingException ex) { warning = "Metadaten konnten nicht gelesen werden: " + ex.Message; }
        }
        var fallback = ArchivePlan.FindFallbackDate(file)
            ?? throw new InvalidOperationException("Kein verlässliches Datum in Metadaten oder Dateiinformationen gefunden.");
        string source = fallback.Source switch
        {
            "file-modified" => "Änderungsdatum der Datei",
            "filename" => "Datum im Dateinamen",
            "file-created" => "Erstellungsdatum der Datei",
            _ => fallback.Source
        };
        return (fallback.Date, source, warning ?? "Kein gültiges Aufnahmedatum; Ersatzdatum bitte prüfen.");
    }

    private static bool IsUsableMediaDate(DateOnly date) =>
        date >= new DateOnly(1980, 1, 1) && date <= DateOnly.FromDateTime(DateTime.Now);

    private static bool TryWhatsAppFilenameDate(string file, out DateOnly date)
    {
        date = default;
        Match match = Regex.Match(Path.GetFileNameWithoutExtension(file),
            @"(?:^|[-_])(?<date>20\d{6})(?=$|[-_.\s])", RegexOptions.CultureInvariant);
        return match.Success && DateOnly.TryParseExact(match.Groups["date"].Value, "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            && IsUsableMediaDate(date);
    }

    private static bool TryDatedParentFolder(string file, string inputRoot, out DateOnly date)
    {
        string root = Path.GetFullPath(inputRoot);
        string? current = Path.GetDirectoryName(Path.GetFullPath(file));
        while (current is not null && ArchivePlan.IsWithin(root, current))
        {
            Match match = Regex.Match(Path.GetFileName(current),
                @"^(?<date>20\d{2}[-_.]?\d{2}[-_.]?\d{2})(?=$|[-_.\s])", RegexOptions.CultureInvariant);
            if (match.Success && DateOnly.TryParseExact(match.Groups["date"].Value,
                ["yyyyMMdd", "yyyy-MM-dd", "yyyy_MM_dd", "yyyy.MM.dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date) && IsUsableMediaDate(date))
                return true;
            if (Paths.Equals(current, root)) break;
            current = Path.GetDirectoryName(current);
        }
        date = default;
        return false;
    }

    public async Task<PhotoSnapshot> ApplyAsync(PhotoApplyRequest request)
    {
        await gate.WaitAsync();
        try
        {
            if (state != "ready" || planId is null || request?.PlanId != planId)
                throw new InvalidOperationException("Die Vorschau ist nicht mehr aktuell. Bitte erneut erstellen.");
            if (entries.Count == 0) throw new InvalidOperationException("Es gibt keine Medien zum Sortieren.");
            state = "applying";
            processed = 0;
            total = entries.Count;
            message = "Medien werden sortiert.";
            _ = Task.Run(() => RunAsync(request.Move));
            return Snapshot();
        }
        finally { gate.Release(); }
    }

    private async Task RunAsync(bool move)
    {
      try
      {
        foreach (PhotoEntry entry in entries)
        {
            await gate.WaitAsync();
            try { currentSource = entry.Source; }
            finally { gate.Release(); }
            PhotoLog result;
            string destination = entry.Destination;
            bool stopForSmbError = false;
            try
            {
                string source = ArchivePlan.LocalPath(entry.Source);
                string target = ArchivePlan.LocalPath(entry.Destination);
                string root = inputs.Select(ArchivePlan.LocalPath).First(item => ArchivePlan.IsWithin(source, item));
                string targetRoot = ArchivePlan.LocalPath(output!);
                if (!System.IO.Directory.Exists(targetRoot))
                    throw new DirectoryNotFoundException("Der Zielordner ist nicht mehr verfügbar.");
                ArchivePlan.RejectSymlinks(root, source);
                ArchivePlan.RejectSymlinks(targetRoot, Path.GetDirectoryName(target)!);
                var sourceInfo = new FileInfo(source);
                if (!sourceInfo.Exists || sourceInfo.Length != entry.Length || sourceInfo.LastWriteTimeUtc != entry.LastWriteTimeUtc)
                    throw new IOException("Quelldatei wurde seit der Vorschau verändert.");
                string hash = await ArchivePlan.HashAsync(source);
                sourceInfo.Refresh();
                if (!sourceInfo.Exists || sourceInfo.Length != entry.Length || sourceInfo.LastWriteTimeUtc != entry.LastWriteTimeUtc)
                    throw new IOException("Quelldatei wurde seit der Vorschau verändert.");
                string originalTarget = target;
                int suffix = 2;
                bool identical = false;
                while (File.Exists(target) || System.IO.Directory.Exists(target))
                {
                    ArchivePlan.RejectSymlinks(targetRoot, target);
                    if (File.Exists(target) && await ArchivePlan.HashAsync(target) == hash)
                    {
                        identical = true;
                        break;
                    }
                    target = Path.Combine(Path.GetDirectoryName(originalTarget)!,
                        Path.GetFileNameWithoutExtension(originalTarget) + "_" + suffix++ + Path.GetExtension(originalTarget));
                }
                destination = SmbPaths.IsSmb(output!) ? SmbPaths.Child(output!, Path.GetRelativePath(targetRoot, target)) : target;
                if (identical)
                    result = new(entry.Source, destination, "skipped", "Identischer Inhalt (SHA-256); Quelle bleibt erhalten.");
                else
                {
                    System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    ArchivePlan.RejectSymlinks(targetRoot, Path.GetDirectoryName(target)!);
                    await ArchivePlan.CopyStreamAsync(source, target);
                    if (await ArchivePlan.HashAsync(target) != hash || await ArchivePlan.HashAsync(source) != hash)
                        throw new IOException("Quelle oder Kopie wurde verändert. Beide Dateien bitte prüfen.");
                    if (move) File.Delete(source);
                    result = new(entry.Source, destination, "success", move ? "Verschoben" : "Kopiert");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                result = new(entry.Source, destination, "failed", ex.Message);
                stopForSmbError = ex is IOException or UnauthorizedAccessException
                    && (SmbPaths.IsSmb(entry.Source) || SmbPaths.IsSmb(entry.Destination));
            }
            await gate.WaitAsync();
            try
            {
                log.Add(result);
                processed++;
                if (stopForSmbError)
                {
                    state = "error";
                    currentSource = null;
                    message = $"SMB-Dateizugriff fehlgeschlagen; Verarbeitung nach {processed} von {entries.Count} Medien angehalten. "
                        + "Bitte Verbindung und Protokoll prüfen, bevor eine neue Vorschau erstellt wird.";
                }
            }
            finally { gate.Release(); }
            if (stopForSmbError) return;
        }
        await gate.WaitAsync();
        try
        {
            state = "completed";
            currentSource = null;
            message = $"{log.Count(item => item.Status == "success")} sortiert, {log.Count(item => item.Status == "skipped")} übersprungen, {log.Count(item => item.Status == "failed")} fehlgeschlagen.";
        }
        finally { gate.Release(); }
      }
      catch (Exception ex)
      {
        logger.LogError(ex, "Mediensortierung wurde abgebrochen");
        await gate.WaitAsync();
        try { state = "error"; currentSource = null; message = "Mediensortierung abgebrochen: " + ex.Message; }
        finally { gate.Release(); }
      }
    }
}
