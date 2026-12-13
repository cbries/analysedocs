using System.Text.Json;
using System.Security.Cryptography;

namespace AnalyseDocs.Web;

internal static class LocalStorage
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string DataDirectory
    {
        get
        {
            string path = AnalysisHistory.DataDirectory;
            EnsureDirectory(path);
            return path;
        }
    }

    public static void EnsureDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static async Task<T> ReadAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException($"Datei ist leer: {path}");
    }

    public static async Task<(T Value, string Hash)> ReadWithHashAsync<T>(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        T value = JsonSerializer.Deserialize<T>(bytes, JsonOptions)
            ?? throw new InvalidOperationException($"Datei ist leer: {path}");
        return (value, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public static async Task<string> WriteAsync<T>(string path, T value, bool create = false)
    {
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("Ungültiger Dateipfad.");
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"Ordner existiert nicht: {directory}");
        string temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options))
                await stream.WriteAsync(bytes);
            File.Move(temporary, path, overwrite: !create);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
