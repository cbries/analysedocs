using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;

internal static class WordConverter
{
    internal static async Task<string> ConvertAsync(string source, string directory, CancellationToken cancellationToken = default)
    {
        string extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".doc" or ".docx"))
            throw new ArgumentException("Nur Word-Dateien (.doc und .docx) können konvertiert werden.");

        string input = Path.Combine(directory, "source" + extension);
        string pdf = Path.Combine(directory, "source.pdf");
        string profile = Path.Combine(directory, "profile");
        string user = Path.Combine(profile, "user");
        Directory.CreateDirectory(user);
        await File.WriteAllTextAsync(Path.Combine(user, "registrymodifications.xcu"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <oor:items xmlns:oor="http://openoffice.org/2001/registry">
              <item oor:path="/org.openoffice.Office.Common/Security/Scripting">
                <prop oor:name="DisableMacrosExecution" oor:op="fuse"><value>true</value></prop>
              </item>
              <item oor:path="/org.openoffice.Office.Writer/Content/Update">
                <prop oor:name="Link" oor:op="fuse"><value>0</value></prop>
              </item>
            </oor:items>
            """, cancellationToken);
        await using (var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        await using (var copy = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await original.CopyToAsync(copy, cancellationToken);
        ValidateWordFile(input, extension);

        var start = new ProcessStartInfo("libreoffice")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, CreateNoWindow = true
        };
        foreach (string arg in new[] { "-env:UserInstallation=" + new Uri(profile).AbsoluteUri, "--headless", "--norestore",
                     "--nodefault", "--nofirststartwizard", "--convert-to", "pdf:writer_pdf_Export", "--outdir", directory, input })
            start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("LibreOffice konnte nicht gestartet werden.");
            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
                await Task.WhenAll(stdout, stderr);
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("LibreOffice-Konvertierung überschritt das Zeitlimit.");
            }
            string error = (await stderr).Trim();
            string output = (await stdout).Trim();
            if (process.ExitCode != 0 || !File.Exists(pdf) || new FileInfo(pdf).Length == 0)
                throw new InvalidOperationException($"Word-Dokument konnte nicht in eine Vorschau konvertiert werden. {error} {output}".Trim());
            return pdf;
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("LibreOffice Writer wurde nicht gefunden. Bitte LibreOffice installieren, um Word-Dokumente zu verarbeiten.", ex);
        }
    }

    private static void ValidateWordFile(string input, string extension)
    {
        if (extension == ".docx")
        {
            try
            {
                using var archive = ZipFile.OpenRead(input);
                if (archive.GetEntry("word/document.xml") is not null) return;
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException("Word-Dokument konnte nicht konvertiert werden: ungültige oder verschlüsselte DOCX-Datei.", ex);
            }
        }
        else
        {
            using var stream = File.OpenRead(input);
            Span<byte> signature = stackalloc byte[8];
            if (stream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length
                && signature.SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }))
                return;
        }
        throw new InvalidOperationException("Word-Dokument konnte nicht konvertiert werden: ungültige oder nicht unterstützte Datei.");
    }

    internal static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "analysedocs-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
