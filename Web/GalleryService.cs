using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.StaticFiles;

namespace AnalyseDocs.Web;

public sealed record GalleryLoadRequest(string? Path, bool Reuse = false);
public sealed record GalleryPrepareRequest(string? IndexId, int Id, string? Variant);
public sealed record GalleryRejectRequest(string? IndexId, int Id, int PageNumber = 1, int? Year = null,
    int? Month = null, string? From = null, string? To = null, string Kind = "all", string Order = "newest");
internal sealed record GalleryItem(int Id, string Name, string RelativePath, string? Date, bool IsVideo,
    bool BrowserImage, long Length);
internal sealed record GalleryPage(string IndexId, string Path, int Total, int PhotoCount, int VideoCount,
    int UndatedCount, IReadOnlyList<int> Years, int Matching, int Page, int PageCount, IReadOnlyList<GalleryItem> Items);
internal sealed record GalleryFile(string Path, string ContentType, string Name);
internal sealed record GalleryRejectResult(GalleryPage Gallery, string Destination, string? Warning = null);

internal sealed class GalleryService
{
    internal const int PageSize = 24;
    private const string RejectedDirectory = "0000-00-00";
    private sealed record IndexedFile(GalleryItem Item, string Path, DateOnly? Date, DateTime Modified);
    private sealed record Index(string Id, string Root, string LocalRoot, IReadOnlyList<IndexedFile> Files);
    private sealed record RejectedFile(string RelativePath, long Length, DateTime Modified,
        string DestinationName, long DestinationLength, DateTime DestinationModified);
    private static readonly HashSet<string> BrowserImages = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".avif" };
    private readonly SemaphoreSlim scanGate = new(1, 1);
    private readonly SemaphoreSlim previewGate = new(1, 1);
    private readonly SemaphoreSlim videoGate = new(1, 1);
    private Index? index;

    public async Task<GalleryPage> LoadAsync(string? requested, CancellationToken cancellationToken = default, bool reuse = false)
    {
        if (string.IsNullOrWhiteSpace(requested)) throw new ArgumentException("Bitte einen Medienarchivordner auswählen.");
        string root = ArchivePlan.NormalizeInput(requested);
        string local = ArchivePlan.LocalPath(root);
        await scanGate.WaitAsync(cancellationToken);
        try
        {
            Index? current = Volatile.Read(ref index);
            if (reuse && current is not null && current.Root == root && current.LocalRoot == local)
                return Query(current, 1, null, null, null, null, "all", "newest");
            var rejected = (await ReadRejectedAsync(root, cancellationToken))
                .ToDictionary(item => item.RelativePath, StringComparer.Ordinal);
            Index loaded = await Task.Run(() =>
            {
                if (!Directory.Exists(local)) throw new DirectoryNotFoundException("Der Medienarchivordner existiert nicht oder ist nicht eingebunden.");
                ArchivePlan.RejectSymlinks(local, local);
                var files = new List<IndexedFile>();
                foreach (string path in EnumerateArchive(local))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!PhotoService.IsSupported(path)) continue;
                    ArchivePlan.RejectSymlinks(local, path);
                    var info = new FileInfo(path);
                    string relative = Path.GetRelativePath(local, path);
                    if (rejected.TryGetValue(relative, out RejectedFile? saved)
                        && saved.Length == info.Length && saved.Modified == info.LastWriteTimeUtc)
                    {
                        string rejectedPath = Path.Combine(local, RejectedDirectory, saved.DestinationName);
                        ArchivePlan.RejectSymlinks(local, rejectedPath);
                        var copy = new FileInfo(rejectedPath);
                        if (copy.Exists && copy.Length == saved.DestinationLength
                            && copy.LastWriteTimeUtc == saved.DestinationModified) continue;
                    }
                    DateOnly? date = FolderDate(Path.GetDirectoryName(path)!, local);
                    var item = new GalleryItem(files.Count, info.Name, relative,
                        date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), PhotoService.IsVideo(path),
                        BrowserImages.Contains(info.Extension), info.Length);
                    files.Add(new(item, path, date, info.LastWriteTimeUtc));
                }
                return new Index(Guid.NewGuid().ToString("N"), root, local, files);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref index, loaded);
            return Query(loaded, 1, null, null, null, null, "all", "newest");
        }
        finally { scanGate.Release(); }
    }

    private static string RejectedIndexPath(string root) => Path.Combine(LocalStorage.DataDirectory,
        "gallery-rejected-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root))) + ".json");

    private static async Task<List<RejectedFile>> ReadRejectedAsync(string root, CancellationToken cancellationToken = default)
    {
        string path = RejectedIndexPath(root);
        if (!File.Exists(path)) return [];
        var files = await LocalStorage.ReadAsync<List<RejectedFile>>(path, cancellationToken);
        if (files.Any(item => item is null || string.IsNullOrEmpty(item.RelativePath)
                || string.IsNullOrEmpty(item.DestinationName)
                || Path.GetFileName(item.DestinationName) != item.DestinationName)
            || files.Select(item => item.RelativePath).Distinct(StringComparer.Ordinal).Count() != files.Count)
            throw new InvalidOperationException("Der Sortierindex der Galerie ist ungültig. Bitte die Indexdatei prüfen: " + path);
        return files;
    }

    private static IEnumerable<string> EnumerateArchive(string root)
    {
        var top = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string file in Directory.EnumerateFiles(root, "*", top)) yield return file;
        foreach (string directory in Directory.EnumerateDirectories(root, "*", top))
        {
            if (Path.GetFileName(directory) == RejectedDirectory) continue;
            foreach (string file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            }))
                yield return file;
        }
    }

    public async Task<GalleryRejectResult> RejectAsync(GalleryRejectRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.IndexId))
            throw new ArgumentException("Bitte ein Foto aus der geladenen Galerie auswählen.");
        await scanGate.WaitAsync(cancellationToken);
        try
        {
            Index current = Current(request.IndexId);
            Query(current, request.PageNumber, request.Year, request.Month, request.From, request.To, request.Kind, request.Order);
            if (request.Id < 0 || request.Id >= current.Files.Count) throw new ArgumentException("Das Foto wurde nicht gefunden.");
            IndexedFile file = current.Files[request.Id];
            if (file.Item.IsVideo) throw new InvalidOperationException("Mit dieser Aktion können nur Fotos aussortiert werden.");
            ValidateSource(current, file);
            var remaining = current.Files.Where(item => item.Item.Id != request.Id)
                .Select((item, id) => item with { Item = item.Item with { Id = id } }).ToArray();
            Index updated = current with { Id = Guid.NewGuid().ToString("N"), Files = remaining };
            GalleryPage page = Query(updated, request.PageNumber, request.Year, request.Month, request.From, request.To, request.Kind, request.Order);
            string directory = Path.Combine(current.LocalRoot, RejectedDirectory);
            ArchivePlan.RejectSymlinks(current.LocalRoot, directory);
            Directory.CreateDirectory(directory);
            ArchivePlan.RejectSymlinks(current.LocalRoot, directory);
            bool smb = SmbPaths.IsSmb(current.Root);
            string? hash = smb ? await ArchivePlan.HashAsync(file.Path) : null;
            ValidateSource(current, file);
            string target = Path.Combine(directory, file.Item.Name);
            int suffix = 2;
            bool existingCopy = false;
            while (File.Exists(target) || Directory.Exists(target))
            {
                if (smb && File.Exists(target))
                {
                    ArchivePlan.RejectSymlinks(current.LocalRoot, target);
                    if (new FileInfo(target).Length == file.Item.Length && await ArchivePlan.HashAsync(target) == hash)
                    {
                        existingCopy = true;
                        break;
                    }
                }
                target = Path.Combine(directory, Path.GetFileNameWithoutExtension(file.Item.Name) + "_" + suffix++ + Path.GetExtension(file.Item.Name));
            }
            ArchivePlan.RejectSymlinks(current.LocalRoot, target);
            ValidateSource(current, file);
            cancellationToken.ThrowIfCancellationRequested();
            string destination = smb
                ? SmbPaths.Child(current.Root, Path.GetRelativePath(current.LocalRoot, target)) : target;
            string? warning = null;
            if (smb)
            {
                if (!existingCopy) await ArchivePlan.CopyStreamAsync(file.Path, target);
                try
                {
                    if (await ArchivePlan.HashAsync(target) != hash || await ArchivePlan.HashAsync(file.Path) != hash)
                        throw new IOException("Quelle oder Kopie wurde verändert.");
                    ValidateSource(current, file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new IOException($"Die Kopie unter {destination} konnte nicht geprüft werden: {ex.Message} Die Quelle wurde nicht entfernt; bitte beide Dateien prüfen.", ex);
                }
                try
                {
                    File.Delete(file.Path);
                    if (File.Exists(file.Path)) throw new IOException("Die Quelldatei ist weiterhin vorhanden.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    try
                    {
                        if (await ArchivePlan.HashAsync(target) != hash || await ArchivePlan.HashAsync(file.Path) != hash)
                            throw new IOException("Quelle oder Kopie wurde verändert.");
                        ValidateSource(current, file);
                        var copy = new FileInfo(target);
                        var rejected = await ReadRejectedAsync(current.Root);
                        rejected.RemoveAll(item => item.RelativePath == file.Item.RelativePath);
                        rejected.Add(new(file.Item.RelativePath, file.Item.Length, file.Modified,
                            copy.Name, copy.Length, copy.LastWriteTimeUtc));
                        await LocalStorage.WriteAsync(RejectedIndexPath(current.Root), rejected);
                    }
                    catch (Exception indexError) when (indexError is IOException or UnauthorizedAccessException
                        or InvalidOperationException or System.Text.Json.JsonException)
                    {
                        throw new IOException($"Die geprüfte Kopie liegt unter {destination}; die Quelle konnte nicht entfernt und der Sortierindex nicht gespeichert werden: {indexError.Message} Bitte beide Dateien prüfen.", indexError);
                    }
                    warning = $"Das Original konnte nicht entfernt werden ({ex.Message}). Es bleibt im Quellordner und wird durch den Sortierindex ausgeblendet. Bitte die Schreib- und Löschrechte prüfen.";
                }
            }
            else File.Move(file.Path, target, overwrite: false);
            Volatile.Write(ref index, updated);
            return new(page, destination, warning);
        }
        finally { scanGate.Release(); }
    }

    public GalleryPage List(string indexId, int page = 1, int? year = null, int? month = null,
        string? from = null, string? to = null, string kind = "all", string order = "newest") =>
        Query(Current(indexId), page, year, month, from, to, kind, order);

    private Index Current(string id)
    {
        Index current = Volatile.Read(ref index) ?? throw new InvalidOperationException("Bitte zuerst das Medienarchiv laden.");
        if (!string.Equals(current.Id, id, StringComparison.Ordinal))
            throw new InvalidOperationException("Das Medienarchiv wurde neu geladen. Bitte die Galerie aktualisieren.");
        return current;
    }

    private static GalleryPage Query(Index current, int page, int? year, int? month, string? from, string? to,
        string kind, string order)
    {
        if (page < 1 || year is < 1 or > 9999 || month is < 1 or > 12
            || kind is not ("all" or "photos" or "videos") || order is not ("newest" or "oldest"))
            throw new ArgumentException("Ungültiger Galerie-Filter.");
        DateOnly? start = ParseDate(from), end = ParseDate(to);
        if (start > end) throw new ArgumentException("Das Startdatum darf nicht nach dem Enddatum liegen.");
        var filtered = current.Files.Where(file =>
            (year is null || file.Date?.Year == year) && (month is null || file.Date?.Month == month)
            && (start is null || file.Date >= start) && (end is null || file.Date <= end)
            && (kind == "all" || file.Item.IsVideo == (kind == "videos")));
        var dated = filtered.OrderBy(file => file.Date is null);
        var ordered = order == "oldest" ? dated.ThenBy(file => file.Date) : dated.ThenByDescending(file => file.Date);
        var matches = ordered.ThenBy(file => file.Item.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
        int pages = Math.Max(1, (matches.Length + PageSize - 1) / PageSize);
        page = Math.Min(page, pages);
        return new(current.Id, current.Root, current.Files.Count, current.Files.Count(file => !file.Item.IsVideo),
            current.Files.Count(file => file.Item.IsVideo), current.Files.Count(file => file.Date is null),
            current.Files.Where(file => file.Date is not null).Select(file => file.Date!.Value.Year).Distinct().OrderDescending().ToArray(),
            matches.Length, page, pages, matches.Skip((page - 1) * PageSize).Take(PageSize).Select(file => file.Item).ToArray());
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ArgumentException("Bitte ein gültiges Datum im Format JJJJ-MM-TT angeben.");
        return date;
    }

    private static DateOnly? FolderDate(string directory, string root)
    {
        while (ArchivePlan.IsWithin(directory, root))
        {
            if (DateOnly.TryParseExact(Path.GetFileName(directory), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date)) return date;
            if (Path.TrimEndingDirectorySeparator(directory) == Path.TrimEndingDirectorySeparator(root)) break;
            directory = Path.GetDirectoryName(directory)!;
        }
        return null;
    }

    public async Task<GalleryFile> MediaAsync(string indexId, int id, string variant,
        CancellationToken cancellationToken = default)
    {
        Index current = Current(indexId);
        if (id < 0 || id >= current.Files.Count) throw new ArgumentException("Das Medium wurde nicht gefunden.");
        IndexedFile file = current.Files[id];
        ValidateSource(current, file);
        if (variant == "original")
        {
            var types = new FileExtensionContentTypeProvider();
            if (!types.TryGetContentType(file.Path, out string? contentType)) contentType = "application/octet-stream";
            return new(file.Path, contentType, file.Item.Name);
        }
        if (variant is not ("thumbnail" or "image" or "video")
            || variant == "video" && !file.Item.IsVideo || variant == "image" && file.Item.IsVideo)
            throw new ArgumentException("Ungültige Medienvorschau.");
        string extension = variant == "video" ? ".mp4" : ".jpg";
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"gallery-v1|{file.Path}|{file.Item.Length}|{file.Modified.Ticks}|{variant}")));
        string cache = Path.Combine(LocalStorage.DataDirectory, "gallery-cache");
        LocalStorage.EnsureDirectory(cache);
        ArchivePlan.RejectSymlinks(cache, cache);
        string target = Path.Combine(cache, key + extension);
        SemaphoreSlim gate = variant == "video" ? videoGate : previewGate;
        await gate.WaitAsync(cancellationToken);
        try
        {
            ArchivePlan.RejectSymlinks(cache, target);
            if (!File.Exists(target))
            {
                string temporary = Path.Combine(cache, "." + Guid.NewGuid().ToString("N") + extension);
                try
                {
                    await ConvertAsync(file, temporary, variant, cancellationToken);
                    ValidateSource(current, file);
                    File.Move(temporary, target);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            if (new FileInfo(target).Length == 0) throw new IOException("Die Medienvorschau ist leer. Bitte den Galerie-Cache prüfen.");
            return new(target, variant == "video" ? "video/mp4" : "image/jpeg",
                Path.GetFileNameWithoutExtension(file.Item.Name) + extension);
        }
        finally { gate.Release(); }
    }

    private static void ValidateSource(Index current, IndexedFile file)
    {
        ArchivePlan.RejectSymlinks(current.LocalRoot, file.Path);
        var info = new FileInfo(file.Path);
        if (!info.Exists || info.Length != file.Item.Length || info.LastWriteTimeUtc != file.Modified)
            throw new IOException("Das Medium wurde seit dem Laden verändert oder entfernt. Bitte die Galerie aktualisieren.");
    }

    private static async Task ConvertAsync(IndexedFile file, string target, string variant, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, CreateNoWindow = true
        };
        string format = Path.GetExtension(file.Path).ToLowerInvariant() switch
        {
            ".mp4" or ".mov" or ".m4v" or ".3gp" or ".3g2" => "mov",
            ".mkv" or ".webm" => "matroska", ".avi" => "avi", ".wmv" => "asf",
            ".mpg" or ".mpeg" => "mpeg", ".mts" or ".m2ts" => "mpegts", ".ogv" => "ogg",
            ".gif" => "gif", _ => "image2"
        };
        var args = new List<string> { "-nostdin", "-hide_banner", "-loglevel", "error", "-n",
            "-protocol_whitelist", "file,pipe", "-threads", "1", "-filter_threads", "1", "-f", format };
        if (format == "image2") args.AddRange(["-pattern_type", "none"]);
        args.AddRange(["-i", file.Path, "-map", "0:v:0", "-threads", "1"]);
        if (variant == "video")
            args.AddRange(["-map", "0:a:0?", "-vf", "scale='min(1920,iw)':'min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
                "-c:v", "libx264", "-preset", "fast", "-crf", "23", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart"]);
        else
        {
            int size = variant == "thumbnail" ? 320 : 2048;
            args.AddRange(["-frames:v", "1", "-vf", $"scale='min({size},iw)':'min({size},ih)':force_original_aspect_ratio=decrease",
                "-q:v", "3", "-update", "1"]);
        }
        args.Add(target);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg konnte nicht gestartet werden.");
            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(variant == "video" ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
                await Task.WhenAll(stdout, stderr);
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Die Medienvorschau überschritt das Zeitlimit.");
            }
            await stdout;
            string error = (await stderr).Trim();
            if (process.ExitCode != 0 || !File.Exists(target) || new FileInfo(target).Length == 0)
                throw new InvalidOperationException("Dieses Medienformat konnte nicht für den Browser vorbereitet werden. "
                    + error[..Math.Min(error.Length, 1600)]);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Für Medienvorschauen wird FFmpeg benötigt. Bitte FFmpeg installieren.", ex);
        }
    }
}
