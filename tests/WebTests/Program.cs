using AnalyseDocs.Web;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

string root = Path.Combine(Path.GetTempPath(), "analysedocs-webtests-" + Guid.NewGuid().ToString("N"));
string? oldDirectory = Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR");
Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", root);
try
{
    var store = new LearningStore();
    var entry = new PlanEntry("/eingang/a.pdf", "Rechnungen", "20240320-Rechnung-A.pdf", "hash", "2024-03-20",
        "Test", 1, 1, "Rechnungen", "20240320-Rechnung-A.pdf");
    await store.RememberAsync(entry, "Kinder", "20240320-Rechnung-Schule.pdf");
    var rules = await store.LoadAsync();
    var future = new Analysis("2025-01-03", "Rechnung A", "Rechnungen", "Test");
    Analysis corrected = LearningStore.Apply(future, rules);
    Assert(corrected.Category == "Kinder" && corrected.Title == "Rechnung-Schule"
        && corrected.Date == "2025-01-03", "Regel übernimmt Kategorie und Titel, nicht das Datum");
    Assert(LearningStore.Apply(future with { Title = "Rechnung B" }, rules).Category == "Rechnungen",
        "Andere Titel werden nicht verändert");
    Assert(LearningStore.Apply(future with { Category = "Bank" }, rules).Category == "Bank",
        "Andere Ausgangskategorien werden nicht verändert");
    await store.RememberAsync(entry, "Bank", "20240320-Rechnung-Neu.pdf");
    Assert((await store.LoadAsync()).Count == 1, "Korrektur ersetzt dieselbe Regel");
    await store.DeleteAsync("Rechnungen", "Rechnung-A");
    Assert((await store.LoadAsync()).Count == 0, "Regel kann entfernt werden");

    string planPath = Path.Combine(root, "plan.json");
    var first = new PlanDocument(1, "/eingang", "/archiv", "modell", [entry]);
    await LocalStorage.WriteAsync(planPath, first, create: true);
    bool refused = false;
    try { await LocalStorage.WriteAsync(planPath, first with { Entries = [] }, create: true); }
    catch (IOException) { refused = true; }
    Assert(refused && (await LocalStorage.ReadAsync<PlanDocument>(planPath)).Entries.Count == 1,
        "Neuer Plan überschreibt keine bestehende Datei");
    await LocalStorage.WriteAsync(planPath, first with { Entries = [] });
    Assert((await LocalStorage.ReadAsync<PlanDocument>(planPath)).Entries.Count == 0,
        "Atomarer Zwischenstand ist lesbar");
    var (loadedPlan, planHash) = await LocalStorage.ReadWithHashAsync<PlanDocument>(planPath);
    Assert(loadedPlan.Entries.Count == 0 && planHash == Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(planPath))),
        "Planinhalt und Prüfsumme werden gemeinsam gelesen");
    const string legacy = """{"Version":1,"Input":"/eingang","Output":"/archiv","Model":"modell","Entries":[]}""";
    var legacyPlan = JsonSerializer.Deserialize<PlanDocument>(legacy, LocalStorage.JsonOptions);
    Assert(legacyPlan?.MaxPages == 3 && legacyPlan.Limit is null, "Ältere CLI-Pläne bleiben lesbar");
    Assert(!Directory.EnumerateFiles(root, "*.tmp").Any(), "Temporäre Dateien werden entfernt");

    string parent = Path.Combine(root, "Ordnerauswahl");
    Directory.CreateDirectory(Path.Combine(parent, "Ä & <Test>"));
    Directory.CreateDirectory(Path.Combine(parent, "Leer"));
    await File.WriteAllTextAsync(Path.Combine(parent, "datei.txt"), "keine Auswahl");
    var listing = DirectoryBrowser.List(parent);
    Assert(listing.Path == parent && listing.Parent == root
        && listing.Directories.Select(d => d.Name).Order().SequenceEqual(new[] { "Leer", "Ä & <Test>" }.Order()),
        "Ordnerauswahl zeigt vorhandene Unterordner und ihren Elternpfad, aber keine Dateien");
    Assert(DirectoryBrowser.List(Path.GetPathRoot(parent)).Parent is null, "Dateisystemwurzel hat keinen Elternordner");
    bool missingRejected = false;
    try { DirectoryBrowser.List(Path.Combine(parent, "nicht-vorhanden")); }
    catch (DirectoryNotFoundException) { missingRejected = true; }
    Assert(missingRejected, "Nicht vorhandene Ordner melden einen Fehler");
    await TestSkippedDocuments(root);
    await TestAnalysisLog(root);
    await TestPhotoSorting(root);
    await TestVideoSorting(root);
    await TestMediaDuplicates(root);
    await TestGallery(root);
    await TestGalleryReject(root);
    if (Environment.GetEnvironmentVariable("ANALYSEDOCS_TEST_FFMPEG") == "1")
    {
        await TestVideoMetadata(root);
        await TestGalleryPreviews(root);
    }
    await TestDeletePlans(root);
    await TestFallbackDates(root);
    await TestCategories(root);
    await TestTaxReview(root);
    await TestTaxAnalysis(root);
    await TestReviewStatus(root);
    await TestSaveExistingDestination(root);
    await TestMultipleInputs(root);
    await TestApplyDestination(root);
    await TestWordDocuments(root);
    if (Environment.GetEnvironmentVariable("ANALYSEDOCS_TEST_OFFICE") == "1")
        await TestWordConversion(root);
    await TestCategoryDefaultsMigration(root);
    if (OperatingSystem.IsLinux()) await TestSmbInputs(root);
    TestAccessPolicy();
    Console.WriteLine("Alle Web-Speicher- und Regeltests bestanden.");
}
finally
{
    Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", oldDirectory);
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static async Task TestWordConversion(string root)
{
    string input = Path.Combine(root, "word-real-input");
    string output = Path.Combine(root, "word-real-output");
    Directory.CreateDirectory(input);
    string docx = Path.Combine(input, "beispiel.docx");
    using (ZipArchive archive = ZipFile.Open(docx, ZipArchiveMode.Create))
    {
        static void Add(ZipArchive zip, string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
        Add(archive, "[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """);
        Add(archive, "_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);
        Add(archive, "word/document.xml", """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body><w:p><w:r><w:t>Rechnungsdatum: 01.01.2024 - synthetischer Test</w:t></w:r></w:p><w:sectPr/></w:body>
            </w:document>
            """);
    }
    string fixtureProfile = Path.Combine(root, "word-fixture-profile");
    await RunTestProcess("libreoffice", "-env:UserInstallation=" + new Uri(fixtureProfile).AbsoluteUri,
        "--headless", "--convert-to", "doc:MS Word 97", "--outdir", input, docx);
    string doc = Path.Combine(input, "beispiel.doc");
    Assert(File.Exists(doc), "Synthetische DOC-Testdatei wurde erzeugt");
    foreach (string source in new[] { doc, docx })
    {
        string directory = WordConverter.CreateTemporaryDirectory();
        try
        {
            string pdf = await WordConverter.ConvertAsync(source, directory);
            string text = await RunTestProcess("pdftotext", pdf, "-");
            Assert(text.Contains("synthetischer Test", StringComparison.Ordinal), "Word-Konvertierung enthält den Dokumenttext");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    var handler = new WordModelHandler();
    using (var analyzer = new DocumentAnalyzer("test", 1, null, new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") }))
    {
        Analysis analysis = await analyzer.AnalyzeAsync(docx, null);
        Assert(analysis.Pages == 1 && analysis.Date == "2024-01-01"
            && handler.RequestText?.Contains("synthetischer Test", StringComparison.Ordinal) == true,
            "Word-Dokument wird über die PDF-Pipeline mit seinem Inhalt analysiert");
    }
    string broken = Path.Combine(root, "broken.docx");
    await File.WriteAllTextAsync(broken, "keine Word-Datei");
    string temporary = WordConverter.CreateTemporaryDirectory();
    try { await ExpectError(() => WordConverter.ConvertAsync(broken, temporary), "konvertiert"); }
    finally { Directory.Delete(temporary, recursive: true); }

    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => { }));
    await service.StartAsync(new StartRequest(input, output, Path.Combine(root, "word-real-plan.json"), "test", 1, null, Reanalyze: true));
    var result = await WaitForCompletion(service);
    Assert(result.State == "completed" && result.Entries.Count == 2, "Echte DOC- und DOCX-Dateien werden im Plan erfasst");
    using var services = new ServiceCollection().AddSingleton(service).BuildServiceProvider();
    var page = new AnalyseDocs.Web.Pages.IndexModel(services)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    for (int i = 0; i < result.Entries.Count; i++)
    {
        var response = await page.OnGetDocumentAsync(i);
        Assert(response is FileContentResult { ContentType: "application/pdf" } preview
            && preview.FileContents.AsSpan().StartsWith("%PDF-"u8), "Word-Vorschau liefert ein echtes PDF");
    }
}

static async Task<string> RunTestProcess(string command, params string[] arguments)
{
    var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new Exception($"Testprogramm {command} konnte nicht starten.");
    Task<string> output = process.StandardOutput.ReadToEndAsync();
    Task<string> error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    string text = await output;
    string errors = await error;
    if (process.ExitCode != 0) throw new Exception($"{command} fehlgeschlagen: {errors}");
    return text;
}

static async Task TestCategoryDefaultsMigration(string root)
{
    string isolated = Path.Combine(root, "category-migration");
    Directory.CreateDirectory(isolated);
    string? previous = Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR");
    Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", isolated);
    try
    {
        await LocalStorage.WriteAsync(Path.Combine(isolated, "categories.json"), new List<string> { "Sonstiges", "Eigene Kategorie", "rente" });
        var upgraded = await CategoryStore.LoadAsync();
        Assert(upgraded.Contains("Eigene Kategorie") && upgraded.Contains("rente") && upgraded.Contains("Wohnen")
            && upgraded.Count(name => name.Equals("Rente", StringComparison.OrdinalIgnoreCase)) == 1,
            "Bestehende Kategorien werden einmalig ergänzt und ohne Duplikate erhalten");
        await CategoryStore.DeleteAsync("rente");
        await CategoryStore.DeleteAsync("Wohnen");
        Assert(!(await CategoryStore.LoadAsync()).Any(name => name.Equals("Rente", StringComparison.OrdinalIgnoreCase))
            && !(await CategoryStore.LoadAsync()).Contains("Wohnen"),
            "Nach der Aktualisierung entfernte Standardkategorien bleiben entfernt");
    }
    finally { Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", previous); }
}

static async Task TestWordDocuments(string root)
{
    string input = Path.Combine(root, "word-input");
    string output = Path.Combine(root, "word-output");
    string planPath = Path.Combine(root, "word-plan.json");
    Directory.CreateDirectory(input);
    foreach (string name in new[] { "a.pdf", "b.DOC", "c.docx", "~$lock.docx", "ignored.txt" })
        await File.WriteAllTextAsync(Path.Combine(input, name), "synthetic " + name);
    Assert(AnalysisService.Count(input, output) == 3, "PDF, DOC und DOCX werden gezählt, Sperrdateien nicht");
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => { }));
    await service.StartAsync(new StartRequest(input, output, planPath, "test", 1, null, Reanalyze: true));
    var result = await WaitForCompletion(service);
    Assert(result.State == "completed" && result.Entries.Count == 3
        && result.Entries.All(entry => ArchivePlan.MatchesSourceExtension(entry.Source, entry.FileName)),
        "Analyse behält für alle drei Formate die Originalendung bei");
    int docIndex = result.Entries.ToList().FindIndex(entry => entry.Source.EndsWith(".DOC", StringComparison.Ordinal));
    PlanEntry doc = result.Entries[docIndex];
    await ExpectError(() => service.SaveAsync(new EditRequest(docIndex, "Rechnungen", "20240101-Anders.pdf", false)), "Dateiendung");
    await service.SaveAsync(new EditRequest(docIndex, "Rechnungen", "20240101-Anders.doc", true, true, 2024));
    int docxIndex = result.Entries.ToList().FindIndex(entry => entry.Source.EndsWith(".docx", StringComparison.Ordinal));
    File.SetLastWriteTime(result.Entries[docxIndex].Source, new DateTime(2023, 7, 5, 12, 0, 0, DateTimeKind.Local));
    await service.SaveAsync(new EditRequest(docxIndex, "Rechnungen", "Ohne-Datum-Test.docx", false));
    await service.FillMissingDatesAsync();
    Assert((await service.SnapshotAsync()).Entries[docxIndex].FileName == "20230705-Test.docx",
        "Ersatzdatum behält die Word-Dateiendung");
    await service.LoadAsync(planPath);
    Assert(await service.SourceAsync(docIndex) == doc.Source, "Word-Original bleibt nach erneutem Laden als Quelle erhalten");
    var plan = await LocalStorage.ReadAsync<PlanDocument>(planPath);
    await ArchivePlan.ApplyAsync(plan, false);
    Assert(plan.Entries.All(entry => File.ReadAllText(Path.Combine(output, entry.Category, entry.FileName)) == File.ReadAllText(entry.Source))
        && File.ReadAllText(Path.Combine(output, "Steuererklärung", "2024", "20240101-Anders.doc")) == File.ReadAllText(doc.Source),
        "Archivierung und Steuerkopie enthalten die unveränderten Originaldateien");
}

static async Task TestMultipleInputs(string root)
{
    string first = Path.Combine(root, "multi-first");
    string nested = Path.Combine(first, "nested");
    string second = Path.Combine(root, "multi-second");
    string output = Path.Combine(root, "multi-output");
    Directory.CreateDirectory(nested);
    Directory.CreateDirectory(second);
    string one = Path.Combine(nested, "one.pdf");
    string two = Path.Combine(second, "two.pdf");
    await File.WriteAllTextAsync(one, "one");
    await File.WriteAllTextAsync(two, "two");
    var inputs = new List<string> { first, nested, second, first };
    Assert(AnalysisService.Count(inputs, output) == 2, "Überlappende Eingabeordner werden beim Zählen dedupliziert");
    int calls = 0;
    string path = Path.Combine(root, "multi-plan.json");
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => calls++));
    await service.StartAsync(new StartRequest(first, output, path, "test", 1, null, Reanalyze: true, Inputs: inputs));
    var snapshot = await WaitForCompletion(service);
    Assert(snapshot.State == "completed" && calls == 2 && snapshot.Entries.Count == 2
        && snapshot.Inputs.SequenceEqual(new[] { first, nested, second }),
        "Mehrere Eingabeordner werden gemeinsam analysiert und im Plan gespeichert");
    var restored = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => calls++));
    await restored.LoadAsync(path);
    Assert((await restored.SnapshotAsync()).Inputs.SequenceEqual(new[] { first, nested, second }),
        "Eingabeordner bleiben nach dem Laden erhalten");
    Assert(await restored.SourceAsync(1) == two, "Dokumentvorschau erlaubt Quellen aus weiteren Eingabeordnern");
    string three = Path.Combine(second, "three.pdf");
    await File.WriteAllTextAsync(three, "three");
    await restored.ResumeAsync();
    snapshot = await WaitForCompletion(restored);
    Assert(snapshot.State == "completed" && calls == 3 && snapshot.Entries.Count == 3,
        "Fortsetzen berücksichtigt neue Dateien aus weiteren Eingabeordnern");
    var plan = await LocalStorage.ReadAsync<PlanDocument>(path);
    var invalid = plan with { Entries = [plan.Entries[0] with { Source = Path.Combine(root, "outside.pdf") }] };
    await ExpectError(() => ArchivePlan.ApplyAsync(invalid, false), "Quellpfad");
    await ArchivePlan.ApplyAsync(plan, false);
    Assert(plan.Entries.All(entry => File.Exists(Path.Combine(output, entry.Category, entry.FileName)))
        && File.Exists(one) && File.Exists(two) && File.Exists(three),
        "Ausführung kopiert Dateien aus allen Eingabeordnern ohne die Quellen zu verändern");
}

static async Task TestSmbInputs(string root)
{
    string bin = Path.Combine(root, "smb-bin");
    string mount = Path.Combine(root, "smb-mount");
    string reconnected = Path.Combine(root, "smb-reconnected");
    string output = Path.Combine(root, "smb-output");
    string planPath = Path.Combine(root, "smb-plan.json");
    Directory.CreateDirectory(bin);
    Directory.CreateDirectory(Path.Combine(mount, "Unter & Ordner"));
    string script = Path.Combine(bin, "gio");
    await File.WriteAllTextAsync(script, """
        #!/bin/sh
        if [ "$1" = "info" ] && [ -d "$TEST_SMB_MOUNT" ]; then
          printf 'local path: %s\n' "$TEST_SMB_MOUNT"
          exit 0
        fi
        if [ "$1" = "mount" ] && [ -n "$TEST_SMB_RECONNECT_FROM" ]; then
          mv "$TEST_SMB_RECONNECT_FROM" "$TEST_SMB_MOUNT"
          exit $?
        fi
        exit 1
        """);
    File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    string? oldPath = Environment.GetEnvironmentVariable("PATH");
    string? oldMount = Environment.GetEnvironmentVariable("TEST_SMB_MOUNT");
    string? oldReconnect = Environment.GetEnvironmentVariable("TEST_SMB_RECONNECT_FROM");
    Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + oldPath);
    Environment.SetEnvironmentVariable("TEST_SMB_MOUNT", mount);
    try
    {
        string source = Path.Combine(mount, "Unter & Ordner", "Scan ä.pdf");
        await File.WriteAllTextAsync(source, "synthetic");
        const string input = "smb://fake-test-server/scans";
        const string folder = "smb://fake-test-server/scans/Unter%20%26%20Ordner";
        var listing = DirectoryBrowser.List(input);
        Assert(listing.Path == input && listing.Parent is null && listing.Directories.Single().Path == folder,
            "SMB-Ordnerauswahl zeigt und kodiert Unterordner");
        Assert(DirectoryBrowser.List(folder).Parent == input, "SMB-Ordnerauswahl navigiert zum Elternordner");
        Assert(AnalysisService.Count([input, folder, mount], output) == 1, "SMB und lokale Überschneidungen werden dedupliziert");
        await ExpectError(() => Task.Run(() => SmbPaths.Normalize("smb://user:password@server/share")), "ohne Zugangsdaten");
        await ExpectError(() => Task.Run(() => SmbPaths.Normalize("smb://server/share/a%2Fb")), "Ungültiger Pfad");
        int calls = 0;
        var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
            (_, _) => new TestAnalyzer(() => calls++));
        await service.StartAsync(new StartRequest(input, output, planPath, "test", 1, null, Reanalyze: true));
        var result = await WaitForCompletion(service);
        var saved = await LocalStorage.ReadAsync<PlanDocument>(planPath);
        Assert(result.State == "completed" && saved.Input == input
            && saved.Entries.Single().Source == folder + "/Scan%20%C3%A4.pdf",
            "Analyse speichert SMB-Adressen statt kurzlebiger lokaler Einhängepfade");
        Assert(await service.SourceAsync(0) == source, "Vorschau öffnet die Quelle über GVFS");
        var history = new AnalysisHistory();
        history.Add(saved.Entries.Single(), planPath);
        Assert(history.Find(source, saved.Entries.Single().Sha256) == planPath, "Historie erkennt denselben Dateinamen über SMB und lokal");
        Directory.Move(mount, reconnected);
        Environment.SetEnvironmentVariable("TEST_SMB_MOUNT", reconnected);
        var restored = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
            (_, _) => new TestAnalyzer(() => calls++));
        await restored.LoadAsync(planPath);
        Assert(await restored.SourceAsync(0) == Path.Combine(reconnected, "Unter & Ordner", "Scan ä.pdf"),
            "Gespeicherter Plan findet eine nach Wiederverbindung veränderte Einhängung");
        await File.WriteAllTextAsync(Path.Combine(reconnected, "neu.pdf"), "new synthetic");
        await File.WriteAllTextAsync(Path.Combine(reconnected, "neu.docx"), "synthetic Word");
        await restored.ResumeAsync();
        result = await WaitForCompletion(restored);
        Assert(result.State == "completed" && calls == 3 && result.Entries.Count == 3
            && result.Entries.Any(entry => entry.Source.EndsWith(".docx", StringComparison.Ordinal)
                && entry.FileName.EndsWith(".docx", StringComparison.Ordinal)), "SMB-Plan kann mit Word-Dateien fortgesetzt werden");
        await ArchivePlan.ApplyAsync(await LocalStorage.ReadAsync<PlanDocument>(planPath), false);
        Assert(result.Entries.All(entry => File.Exists(Path.Combine(output, entry.Category, entry.FileName))),
            "SMB-Quelldateien werden ins Archiv kopiert");
        const string smbOutput = "smb://fake-test-server/scans/Archiv";
        var beforeApply = await restored.SnapshotAsync();
        await restored.ApplyAsync(false, beforeApply.PlanPath, beforeApply.PlanHash, true, smbOutput);
        var applied = await restored.SnapshotAsync();
        Assert(applied.State == "applied" && applied.ApplyProcessed == 3 && applied.ApplyTotal == 3
            && (await LocalStorage.ReadAsync<PlanDocument>(planPath)).Output == smbOutput
            && result.Entries.All(entry => File.Exists(Path.Combine(reconnected, "Archiv", entry.Category, entry.FileName))),
            "Nachträglich gewähltes SMB-Archiv wird gespeichert und über GVFS beschrieben");
        Assert(AnalysisService.Count([input], smbOutput) == 3, "SMB-Archiv wird beim Scannen ausgeschlossen");
        Directory.Move(reconnected, mount);
        Environment.SetEnvironmentVariable("TEST_SMB_MOUNT", Path.Combine(root, "offline"));
        await ExpectError(() => Task.Run(() => DirectoryBrowser.List(input)), "nicht verfügbar");
        Environment.SetEnvironmentVariable("TEST_SMB_MOUNT", reconnected);
        Environment.SetEnvironmentVariable("TEST_SMB_RECONNECT_FROM", mount);
        Assert(AnalysisService.Count([input], smbOutput) == 3, "Nicht verbundene Freigabe wird bei Bedarf wieder verbunden");

        string photoSource = Path.Combine(reconnected, "photo-sources");
        string photoTarget = Path.Combine(reconnected, "photo-target");
        Directory.CreateDirectory(photoSource);
        Directory.CreateDirectory(photoTarget);
        string firstPhoto = Path.Combine(photoSource, "a.jpg");
        string secondPhoto = Path.Combine(photoSource, "b.jpg");
        await File.WriteAllTextAsync(firstPhoto, "first");
        await File.WriteAllTextAsync(secondPhoto, "second");
        File.SetLastWriteTimeUtc(firstPhoto, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(secondPhoto, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var photos = new PhotoService(NullLogger<PhotoService>.Instance);
        await photos.PreviewAsync(new PhotoPreviewRequest([input + "/photo-sources"], input + "/photo-target"));
        PhotoSnapshot photoPreview = await WaitForPhotoCompletion(photos);
        Assert(photoPreview.State == "ready" && photoPreview.Entries.Count == 2, "SMB-Fotovorschau vorbereitet");
        await File.AppendAllTextAsync(firstPhoto, "changed");
        await photos.ApplyAsync(new PhotoApplyRequest(photoPreview.PlanId, false));
        PhotoSnapshot photoResult = await WaitForPhotoCompletion(photos);
        Assert(photoResult.State == "error" && photoResult.Processed == 1
            && photoResult.Log.Count == 1 && photoResult.Log[0].Status == "failed"
            && photoResult.Message!.Contains("angehalten") && File.Exists(secondPhoto)
            && !Directory.EnumerateFileSystemEntries(photoTarget).Any(),
            "SMB-Ein-/Ausgabefehler hält die Fotobearbeitung an, bevor weitere Dateien verarbeitet werden");
        File.SetLastWriteTimeUtc(firstPhoto, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await photos.PreviewAsync(new PhotoPreviewRequest([input + "/photo-sources"], input + "/photo-target"));
        photoPreview = await WaitForPhotoCompletion(photos);
        await File.WriteAllTextAsync(Path.Combine(photoTarget, "2020-01-01"), "directory conflict");
        await photos.ApplyAsync(new PhotoApplyRequest(photoPreview.PlanId, false));
        photoResult = await WaitForPhotoCompletion(photos);
        Assert(photoResult.State == "error" && photoResult.Processed == 1
            && photoResult.Log.Single().Status == "failed" && File.Exists(firstPhoto) && File.Exists(secondPhoto),
            "Fehler beim Anlegen eines SMB-Tagesordners stoppt die Verarbeitung und erhält die Quellen");
        File.Delete(Path.Combine(photoTarget, "2020-01-01"));
        await photos.PreviewAsync(new PhotoPreviewRequest([input + "/photo-sources"], input + "/photo-target"));
        photoPreview = await WaitForPhotoCompletion(photos);
        File.SetUnixFileMode(firstPhoto, UnixFileMode.None);
        try
        {
            await photos.ApplyAsync(new PhotoApplyRequest(photoPreview.PlanId, false));
            photoResult = await WaitForPhotoCompletion(photos);
            Assert(photoResult.State == "error" && photoResult.Processed == 1
                && photoResult.Log.Single().Status == "failed" && File.Exists(secondPhoto),
                "SMB-Berechtigungsfehler stoppt weitere Dateizugriffe");
        }
        finally
        {
            File.SetUnixFileMode(firstPhoto, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        string galleryRoot = Path.Combine(reconnected, "gallery-reject");
        string galleryDay = Path.Combine(galleryRoot, "2024-01-01");
        string galleryRejected = Path.Combine(galleryRoot, "0000-00-00");
        Directory.CreateDirectory(galleryDay);
        Directory.CreateDirectory(galleryRejected);
        string gallerySource = Path.Combine(galleryDay, "photo.jpg");
        await File.WriteAllTextAsync(gallerySource, "SMB photo");
        await File.WriteAllTextAsync(Path.Combine(galleryRejected, "photo.jpg"), "existing");
        var gallery = new GalleryService();
        GalleryPage galleryPage = await gallery.LoadAsync(input + "/gallery-reject");
        var rejected = await gallery.RejectAsync(new(galleryPage.IndexId, galleryPage.Items.Single().Id));
        Assert(!File.Exists(gallerySource) && await File.ReadAllTextAsync(Path.Combine(galleryRejected, "photo_2.jpg")) == "SMB photo"
            && await File.ReadAllTextAsync(Path.Combine(galleryRejected, "photo.jpg")) == "existing"
            && rejected.Gallery.Total == 0,
            "SMB-Aussortieren prüft die Kopie, entfernt die Quelle und überschreibt keine vorhandene Datei");

        if (Environment.UserName != "root")
        {
            string blockedPhoto = Path.Combine(galleryDay, "blocked.jpg");
            string copiedPhoto = Path.Combine(galleryRejected, "blocked.jpg");
            await File.WriteAllTextAsync(blockedPhoto, "photo with protected source");
            await File.WriteAllTextAsync(copiedPhoto, "photo with protected source");
            galleryPage = await gallery.LoadAsync(input + "/gallery-reject");
            UnixFileMode originalMode = File.GetUnixFileMode(galleryDay);
            File.SetUnixFileMode(galleryDay, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                var blocked = await gallery.RejectAsync(new(galleryPage.IndexId, galleryPage.Items.Single().Id));
                Assert(File.Exists(blockedPhoto) && await File.ReadAllTextAsync(copiedPhoto) == "photo with protected source"
                    && !File.Exists(Path.Combine(galleryRejected, "blocked_2.jpg"))
                    && blocked.Warning?.Contains("Sortierindex") == true && blocked.Gallery.Total == 0,
                    "Fehlende Löschrechte erhalten Quelle und vorhandene geprüfte Kopie und melden das Ausblenden");
            }
            finally { File.SetUnixFileMode(galleryDay, originalMode); }
            gallery = new GalleryService();
            Assert((await gallery.LoadAsync(input + "/gallery-reject")).Total == 0,
                "Sortierindex blendet das Original auch nach einem Neustart aus");
            DateTime originalModified = File.GetLastWriteTimeUtc(blockedPhoto);
            await File.AppendAllTextAsync(blockedPhoto, " changed");
            Assert((await gallery.LoadAsync(input + "/gallery-reject")).Total == 1,
                "Eine veränderte Quelle erscheint wieder");
            await File.WriteAllTextAsync(blockedPhoto, "photo with protected source");
            File.SetLastWriteTimeUtc(blockedPhoto, originalModified);
            Assert((await gallery.LoadAsync(input + "/gallery-reject")).Total == 0,
                "Unveränderte Quelle und Kopie bleiben ausgeblendet");
            File.Delete(copiedPhoto);
            Assert((await gallery.LoadAsync(input + "/gallery-reject")).Total == 1,
                "Nach Entfernen der Kopie erscheint die Quelle wieder");

            galleryPage = await gallery.LoadAsync(input + "/gallery-reject");
            string? oldData = Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR");
            string notDirectory = Path.Combine(root, "gallery-index-not-directory");
            await File.WriteAllTextAsync(notDirectory, "test");
            File.SetUnixFileMode(galleryDay, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", notDirectory);
            try
            {
                await ExpectError(() => gallery.RejectAsync(new(galleryPage.IndexId, galleryPage.Items.Single().Id)),
                    "Sortierindex nicht gespeichert");
                Assert(File.Exists(blockedPhoto) && File.Exists(copiedPhoto) && gallery.List(galleryPage.IndexId).Total == 1,
                    "Fehlgeschlagene Indexspeicherung meldet den Fehler und erhält Quelle und Kopie");
            }
            finally
            {
                Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", oldData);
                File.SetUnixFileMode(galleryDay, originalMode);
            }
        }
    }
    finally
    {
        Environment.SetEnvironmentVariable("PATH", oldPath);
        Environment.SetEnvironmentVariable("TEST_SMB_MOUNT", oldMount);
        Environment.SetEnvironmentVariable("TEST_SMB_RECONNECT_FROM", oldReconnect);
    }
}

static async Task TestApplyDestination(string root)
{
    string input = Path.Combine(root, "apply-input");
    string oldOutput = Path.Combine(root, "apply-old");
    string newOutput = Path.Combine(root, "apply-new");
    string planPath = Path.Combine(root, "apply-plan.json");
    Directory.CreateDirectory(input);
    string source = Path.Combine(input, "scan.pdf");
    await File.WriteAllTextAsync(source, "synthetic");
    var entry = new PlanEntry(source, "Bank", "20240101-Test.pdf", await ArchivePlan.HashAsync(source), "2024-01-01", "Test", 1, 1);
    await LocalStorage.WriteAsync(planPath, new PlanDocument(1, input, oldOutput, "test", [entry]), create: true);
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(planPath);
    var before = await service.SnapshotAsync();
    await ExpectError(() => service.ApplyAsync(false, before.PlanPath, "stale", true, newOutput), "geändert");
    await ExpectError(() => service.ApplyAsync(false, before.PlanPath, before.PlanHash, true, "  "), "Archivordner");
    await ExpectError(() => service.ApplyAsync(false, before.PlanPath, before.PlanHash, true, input), "Quellpfad");
    Assert((await LocalStorage.ReadAsync<PlanDocument>(planPath)).Output == oldOutput && !Directory.Exists(newOutput),
        "Veralteter Plan und ungültiges Ziel verändern weder Plan noch Dateien");
    await service.ApplyAsync(false, before.PlanPath, before.PlanHash, true, newOutput);
    var result = await service.SnapshotAsync();
    Assert(result.State == "applied" && result.Output == newOutput && result.ApplyProcessed == 1 && result.ApplyTotal == 1
        && (await LocalStorage.ReadAsync<PlanDocument>(planPath)).Output == newOutput
        && File.Exists(Path.Combine(newOutput, "Bank", entry.FileName)) && !Directory.Exists(oldOutput) && File.Exists(source),
        "Geändertes Ziel wird im Plan gespeichert und ohne neue Analyse ausgeführt");

    string collisionPlan = Path.Combine(root, "apply-collision.json");
    await LocalStorage.WriteAsync(collisionPlan, new PlanDocument(1, input, oldOutput, "test", [entry]), create: true);
    await service.LoadAsync(collisionPlan);
    before = await service.SnapshotAsync();
    await service.ApplyAsync(false, before.PlanPath, before.PlanHash, true, newOutput);
    result = await service.SnapshotAsync();
    Assert(result.State == "apply-partial" && result.ApplyProcessed == 1
        && result.ApplyLog.Single().Status == "skipped" && result.ApplyLog.Single().Message.Contains("existiert bereits")
        && await File.ReadAllTextAsync(Path.Combine(newOutput, "Bank", entry.FileName)) == "synthetic",
        "Zielkollision wird protokolliert und nicht überschrieben");
    var progress = new List<(int Count, string? Source)>();
    await ArchivePlan.ApplyAsync(new PlanDocument(1, input, Path.Combine(root, "apply-progress"), "test", [entry]),
        false, (count, current) => { progress.Add((count, current)); return Task.CompletedTask; });
    Assert(progress.SequenceEqual(new[] { (0, (string?)source), (1, (string?)null) }),
        "Archivierungsfortschritt meldet aktuelles Dokument und abgeschlossene Verarbeitung");

    string batchInput = Path.Combine(root, "apply-batch-input");
    string batchOutput = Path.Combine(root, "apply-batch-output");
    Directory.CreateDirectory(batchInput);
    Directory.CreateDirectory(Path.Combine(batchOutput, "Bank"));
    Directory.CreateDirectory(Path.Combine(batchOutput, "Steuererklärung", "2024"));
    var entries = new List<PlanEntry>();
    foreach (string name in new[] { "collision", "success", "missing", "tax" })
    {
        string file = Path.Combine(batchInput, name + ".pdf");
        await File.WriteAllTextAsync(file, name);
        entries.Add(new PlanEntry(file, "Bank", $"20240101-{name}.pdf", await ArchivePlan.HashAsync(file), null, "Test", 1, 1,
            TaxConfirmed: name == "tax" ? true : null, TaxYear: name == "tax" ? 2024 : null));
    }
    await File.WriteAllTextAsync(Path.Combine(batchOutput, "Bank", entries[0].FileName), "existing");
    await File.WriteAllTextAsync(Path.Combine(batchOutput, "Steuererklärung", "2024", entries[3].FileName), "existing tax");
    File.Delete(entries[2].Source);
    string batchPlan = Path.Combine(root, "apply-batch-plan.json");
    await LocalStorage.WriteAsync(batchPlan, new PlanDocument(1, batchInput, batchOutput, "test", entries), create: true);
    await service.LoadAsync(batchPlan);
    before = await service.SnapshotAsync();
    await service.ApplyAsync(true, before.PlanPath, before.PlanHash, true, batchOutput);
    result = await service.SnapshotAsync();
    Assert(result.State == "apply-partial" && result.ApplyProcessed == 4 && result.ApplyTotal == 4
        && result.ApplyLog.Select(item => item.Status).SequenceEqual(new[] { "skipped", "success", "failed", "skipped" })
        && result.ApplyLog[2].Message.Contains("fehlt") && result.ApplyLog[3].Message.Contains("Steuer-Zieldatei"),
        "Kollisionen und fehlende Quellen werden einzeln protokolliert und andere Dokumente verarbeitet");
    Assert(File.Exists(entries[0].Source) && !File.Exists(entries[1].Source) && File.Exists(entries[3].Source)
        && await File.ReadAllTextAsync(Path.Combine(batchOutput, "Bank", entries[0].FileName)) == "existing"
        && await File.ReadAllTextAsync(Path.Combine(batchOutput, "Bank", entries[1].FileName)) == "success"
        && !File.Exists(Path.Combine(batchOutput, "Bank", entries[3].FileName)),
        "Verschieben entfernt nur erfolgreich archivierte Quellen und überschreibt keine Ziele");
    await service.ApplyAsync(false, result.PlanPath, result.PlanHash, true, batchOutput);
    result = await service.SnapshotAsync();
    Assert(result.State == "apply-partial" && result.ApplyLog.Count == 4
        && result.ApplyLog[1].Status == "skipped",
        "Ein teilweise ausgeführter Plan bleibt erneut ausführbar; frühere Ziele werden nicht überschrieben");

    string raceInput = Path.Combine(root, "apply-race-input");
    string raceOutput = Path.Combine(root, "apply-race-output");
    Directory.CreateDirectory(raceInput);
    var raceEntries = new List<PlanEntry>();
    foreach (string name in new[] { "changed", "collision", "success" })
    {
        string file = Path.Combine(raceInput, name + ".pdf");
        await File.WriteAllTextAsync(file, name);
        raceEntries.Add(new PlanEntry(file, "Bank", $"20240101-{name}.pdf",
            await ArchivePlan.HashAsync(file), null, "Test", 1, 1));
    }
    var raceLog = new List<ArchiveExecutionEntry>();
    await ArchivePlan.ApplyAsync(new PlanDocument(1, raceInput, raceOutput, "test", raceEntries), false,
        async (_, current) =>
        {
            if (current == raceEntries[0].Source) await File.WriteAllTextAsync(current, "changed after preflight");
            if (current == raceEntries[1].Source)
            {
                string directory = Path.Combine(raceOutput, "Bank");
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, raceEntries[1].FileName), "race");
            }
        },
        entry => { raceLog.Add(entry); return Task.CompletedTask; });
    Assert(raceLog.Select(item => item.Status).SequenceEqual(new[] { "failed", "skipped", "success" })
        && File.ReadAllText(Path.Combine(raceOutput, "Bank", raceEntries[1].FileName)) == "race"
        && File.Exists(Path.Combine(raceOutput, "Bank", raceEntries[2].FileName)),
        "Quelländerung und neu entstandene Zielkollision während des Laufs verhindern keine weiteren Dokumente");
}

static async Task TestReviewStatus(string root)
{
    string path = Path.Combine(root, "review-plan.json");
    const string legacy = """{"Version":1,"Input":"/eingang","Output":"/archiv","Model":"test","Entries":[{"Source":"/eingang/a.pdf","Category":"Bank","FileName":"20240101-Test.pdf","Sha256":"hash","Date":"2024-01-01","Reason":"Test","Pages":1,"AnalyzedPages":1}]}""";
    await File.WriteAllTextAsync(path, legacy);
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(path);
    Assert(!(await service.SnapshotAsync()).Entries[0].Reviewed, "Alte Planeinträge beginnen offen");
    await service.SaveAsync(new EditRequest(0, "Bank", "20240101-Test.pdf", false, Reviewed: true));
    Assert((await LocalStorage.ReadAsync<PlanDocument>(path)).Entries[0].Reviewed, "Prüfstatus wird im Plan gespeichert");
    await service.LoadAsync(path);
    Assert((await service.SnapshotAsync()).Entries[0].Reviewed, "Prüfstatus bleibt nach erneutem Laden erhalten");
    await service.SaveAsync(new EditRequest(0, "Bank", "20240101-Test.pdf", false));
    Assert((await service.SnapshotAsync()).Entries[0].Reviewed, "Ältere Anfragen ohne Prüfstatus erhalten ihn");
    await ExpectError(() => service.SaveAsync(new EditRequest(0, "Bank", "../invalid.pdf", false, Reviewed: false)), "ungültig");
    Assert((await LocalStorage.ReadAsync<PlanDocument>(path)).Entries[0].Reviewed, "Fehlgeschlagene Speicherung ändert den Prüfstatus nicht");
    await service.SaveAsync(new EditRequest(0, "Bank", "20240101-Test.pdf", false, Reviewed: false));
    Assert(!(await LocalStorage.ReadAsync<PlanDocument>(path)).Entries[0].Reviewed, "Prüfstatus kann wieder auf offen gesetzt werden");
}

static async Task TestSaveExistingDestination(string root)
{
    string input = Path.Combine(root, "save-collision-input");
    string output = Path.Combine(root, "save-collision-output");
    Directory.CreateDirectory(input);
    Directory.CreateDirectory(Path.Combine(output, "Bank"));
    string first = Path.Combine(input, "one.pdf");
    string second = Path.Combine(input, "two.pdf");
    await File.WriteAllTextAsync(first, "one");
    await File.WriteAllTextAsync(second, "two");
    var entries = new List<PlanEntry>
    {
        new(first, "Bank", "20240101-One.pdf", await ArchivePlan.HashAsync(first), "2024-01-01", "Test", 1, 1),
        new(second, "Bank", "20240101-Two.pdf", await ArchivePlan.HashAsync(second), "2024-01-01", "Test", 1, 1)
    };
    string path = Path.Combine(root, "save-collision-plan.json");
    await LocalStorage.WriteAsync(path, new PlanDocument(1, input, output, "test", entries));
    string destination = Path.Combine(output, "Bank", entries[0].FileName);
    await File.WriteAllTextAsync(destination, "existing");
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(path);
    await service.SaveAsync(new EditRequest(0, "Bank", entries[0].FileName, false, Reviewed: true));
    var snapshot = await service.SnapshotAsync();
    Assert(snapshot.Entries[0].Reviewed && snapshot.Message?.Contains("übersprungen") == true
        && (await LocalStorage.ReadAsync<PlanDocument>(path)).Entries[0].Reviewed,
        "Prüfstatus wird trotz unverändertem bestehendem Ziel gespeichert und vor Überspringen gewarnt");
    await ExpectError(() => service.SaveAsync(new EditRequest(1, "Bank", entries[0].FileName, false)), "im Plan bereits");
    string otherDestination = Path.Combine(output, "Bank", "20240101-Other.pdf");
    await File.WriteAllTextAsync(otherDestination, "other");
    await ExpectError(() => service.SaveAsync(new EditRequest(1, "Bank", "20240101-Other.pdf", false)), "existiert bereits");

    await service.SaveAsync(new EditRequest(0, "Bank", entries[0].FileName, false, true, 2024));
    string taxDirectory = Path.Combine(output, "Steuererklärung", "2024");
    Directory.CreateDirectory(taxDirectory);
    await File.WriteAllTextAsync(Path.Combine(taxDirectory, entries[0].FileName), "tax existing");
    await service.SaveAsync(new EditRequest(0, "Bank", entries[0].FileName, false, true, 2024, Reviewed: true));
    Assert((await service.SnapshotAsync()).Message?.Contains("übersprungen") == true,
        "Unverändertes bestehendes Steuerziel verhindert das Speichern nicht");
    string otherTax = Path.Combine(taxDirectory, entries[1].FileName);
    await File.WriteAllTextAsync(otherTax, "other tax");
    await ExpectError(() => service.SaveAsync(new EditRequest(1, "Bank", entries[1].FileName, false, true, 2024)), "Steuerziel existiert bereits");

    await service.ApplyAsync(false, path, (await service.SnapshotAsync()).PlanHash, true, output);
    snapshot = await service.SnapshotAsync();
    Assert(snapshot.ApplyLog.Select(item => item.Status).SequenceEqual(new[] { "skipped", "success" })
        && await File.ReadAllTextAsync(destination) == "existing"
        && File.Exists(Path.Combine(output, "Bank", entries[1].FileName)),
        "Ausführung überschreibt das bestehende Ziel nicht und verarbeitet weitere Dokumente");
}

static async Task TestTaxAnalysis(string root)
{
    string input = Path.Combine(root, "tax-analysis-input");
    string output = Path.Combine(root, "tax-analysis-output");
    Directory.CreateDirectory(input);
    await File.WriteAllTextAsync(Path.Combine(input, "scan.pdf"), "test");
    int calls = 0;
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => calls++, true));
    string planPath = Path.Combine(root, "tax-analysis-plan.json");
    await service.StartAsync(new StartRequest(input, output, planPath, "test", 1, null, Reanalyze: true));
    var result = await WaitForCompletion(service);
    var saved = await LocalStorage.ReadAsync<PlanDocument>(planPath);
    Assert(result.State == "completed" && calls == 1 && saved.Entries.Single().TaxSuggested == true
        && saved.Entries.Single().TaxConfirmed is null,
        "Steuerhinweis wird in derselben Analyse ermittelt und unbestätigt im Plan gespeichert");
}

static async Task TestTaxReview(string root)
{
    string input = Path.Combine(root, "tax-input");
    string output = Path.Combine(root, "tax-output");
    Directory.CreateDirectory(input);
    string first = Path.Combine(input, "one.pdf");
    string second = Path.Combine(input, "two.pdf");
    await File.WriteAllTextAsync(first, "one");
    await File.WriteAllTextAsync(second, "two");
    var entries = new List<PlanEntry>
    {
        new(first, "Rechnungen", "20240101-Test.pdf", await ArchivePlan.HashAsync(first), "2024-01-01",
            "Test", 1, 1, TaxSuggested: true, TaxReason: "Nachweis"),
        new(second, "Bank", "20240101-Test.pdf", await ArchivePlan.HashAsync(second), "2024-01-01", "Test", 1, 1)
    };
    string path = Path.Combine(root, "tax-plan.json");
    await LocalStorage.WriteAsync(path, new PlanDocument(1, input, output, "test", entries));
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(path);
    Assert((await service.SnapshotAsync()).Entries[0].TaxConfirmed is null,
        "KI-Hinweis beginnt unbestätigt");
    await ExpectError(() => service.SaveAsync(new EditRequest(0, "Rechnungen", entries[0].FileName, false, true)), "Steuerjahr");
    await ExpectError(() => service.SaveAsync(new EditRequest(0, "Rechnungen", entries[0].FileName, false, true, 999)), "Steuerjahr");
    await service.SaveAsync(new EditRequest(0, "Rechnungen", entries[0].FileName, false, true, 2025));
    var saved = (await LocalStorage.ReadAsync<PlanDocument>(path)).Entries[0];
    Assert(saved.TaxConfirmed == true && saved.TaxYear == 2025 && saved.TaxSuggested == true,
        "Bestätigung und abweichendes Steuerjahr werden im Plan gespeichert");
    await ExpectError(() => service.SaveAsync(new EditRequest(1, "Bank", entries[1].FileName, false, true, 2025)), "Steuerziel");
    await service.SaveAsync(new EditRequest(0, "Rechnungen", entries[0].FileName, false, false));
    await service.SaveAsync(new EditRequest(1, "Bank", entries[1].FileName, false, true, 2025));
    await service.LoadAsync(path);
    var restored = (await service.SnapshotAsync()).Entries;
    Assert(restored[0].TaxConfirmed == false && restored[0].TaxYear is null
        && restored[1].TaxConfirmed == true && restored[1].TaxYear == 2025,
        "Ablehnung und Bestätigung bleiben nach erneutem Laden erhalten");
    await ArchivePlan.ApplyAsync(path, false);
    Assert(File.Exists(Path.Combine(output, "Bank", entries[1].FileName))
        && await File.ReadAllTextAsync(Path.Combine(output, "Steuererklärung", "2025", entries[1].FileName)) == "two",
        "Nur bestätigtes Dokument erhält die zusätzliche Steuerkopie");
}

static async Task TestCategories(string root)
{
    var defaults = await CategoryStore.LoadAsync();
    Assert(defaults.Contains("Sonstiges") && !File.Exists(Path.Combine(root, "categories.json")),
        "Ohne Kategorie-Datei gelten die Standardkategorien");
    await CategoryStore.AddAsync("  Vereine  ");
    Assert((await CategoryStore.LoadAsync()).Contains("Vereine")
        && File.Exists(Path.Combine(root, "categories.json")), "Kategorie wird normalisiert und dauerhaft gespeichert");
    await ExpectError(() => CategoryStore.AddAsync("vereine"), "existiert bereits");
    foreach (string invalid in new[] { "../escape", @"a\b", "CON.txt", "foo.", "A:B", "A\nB" })
        await ExpectError(() => CategoryStore.AddAsync(invalid), "ungültig");
    await ExpectError(() => CategoryStore.DeleteAsync("Sonstiges"), "Rückfall");
    await ExpectError(() => CategoryStore.RenameAsync("Sonstiges", "Anderes"), "Rückfall");

    string input = Path.Combine(root, "category-input");
    string output = Path.Combine(root, "category-output");
    Directory.CreateDirectory(input);
    string source = Path.Combine(input, "scan.pdf");
    await File.WriteAllTextAsync(source, "original");
    var entry = new PlanEntry(source, "Vereine", "20240101-Test.pdf", await ArchivePlan.HashAsync(source),
        "2024-01-01", "Test", 1, 1, "Sonstiges", "20240101-Test.pdf", CategorySuggestion: "Hobby");
    string path = Path.Combine(root, "category-plan.json");
    await LocalStorage.WriteAsync(path, new PlanDocument(1, input, output, "test", [entry]));
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(path);
    await service.SaveCategoryAsync(new CategoryRequest("Ehrenamt", "Vereine"));
    Assert(!(await CategoryStore.LoadAsync()).Contains("Vereine")
        && (await service.SnapshotAsync()).Entries[0].Category == "Vereine",
        "Umbenennung lässt alte Planeinträge unverändert");
    await service.SaveAsync(new EditRequest(0, "Vereine", "20240101-Anders.pdf", false));
    await ExpectError(() => service.SaveAsync(new EditRequest(0, "Nicht vorhanden", "20240101-Anders.pdf", false)), "nicht mehr");
    await service.SaveAsync(new EditRequest(0, "Ehrenamt", "20240101-Anders.pdf", false));
    Assert((await service.SnapshotAsync()).Entries[0].CategorySuggestion is null,
        "Übernahme einer Kategorie entfernt den bearbeiteten Vorschlag aus dem Plan");

    var learning = new LearningStore();
    await learning.RememberAsync(entry, "Vereine", "20240101-Geändert.pdf");
    var rules = await learning.LoadAsync();
    var result = LearningStore.Apply(new Analysis(null, "Test", "Sonstiges", "Test"), rules, await CategoryStore.LoadAsync());
    Assert(result.Category == "Sonstiges" && result.Reason.Contains("nicht mehr"),
        "Regeln mit entfernter Zielkategorie werden nicht angewandt");
    await service.DeleteCategoryAsync(new CategoryRequest("Ehrenamt", null));
    await service.LoadAsync(path);
    await service.SaveAsync(new EditRequest(0, "Ehrenamt", "20240101-Ende.pdf", false));
    await ArchivePlan.ApplyAsync(path, false);
    Assert(File.Exists(Path.Combine(output, "Ehrenamt", "20240101-Ende.pdf")),
        "Historischer Plan mit entfernter Kategorie bleibt bearbeitbar und ausführbar");
}

static async Task TestFallbackDates(string root)
{
    string input = Path.Combine(root, "fallback-input");
    string output = Path.Combine(root, "fallback-output");
    Directory.CreateDirectory(input);
    Directory.CreateDirectory(Path.Combine(output, "Rechnungen"));
    string first = Path.Combine(input, "20230705-Scan.pdf");
    string second = Path.Combine(input, "scan.pdf");
    await File.WriteAllTextAsync(first, "one");
    await File.WriteAllTextAsync(second, "two");
    File.SetLastWriteTime(first, new DateTime(2023, 7, 5, 12, 0, 0, DateTimeKind.Local));
    File.SetLastWriteTime(second, new DateTime(2023, 7, 5, 12, 0, 0, DateTimeKind.Local));
    await File.WriteAllTextAsync(Path.Combine(output, "Rechnungen", "20230705-Rechnung.pdf"), "existing");
    var entries = new List<PlanEntry>
    {
        new(first, "Rechnungen", "Ohne-Datum-Rechnung.pdf", await ArchivePlan.HashAsync(first), null, "Test", 1, 1, Reviewed: true),
        new(second, "Rechnungen", "Ohne-Datum-Rechnung-2.pdf", await ArchivePlan.HashAsync(second), null, "Test", 1, 1)
    };
    string path = Path.Combine(root, "fallback-plan.json");
    await LocalStorage.WriteAsync(path, new PlanDocument(1, input, output, "test", entries), create: true);
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await service.LoadAsync(path);
    AnalysisSnapshot beforeUpdate = await service.SnapshotAsync();
    await service.FillMissingDatesAsync();
    var result = (await LocalStorage.ReadAsync<PlanDocument>(path)).Entries;
    Assert(result[0].FileName == "20230705-Rechnung-2.pdf" && result[0].DateSource == "file-modified"
        && result[1].FileName == "20230705-Rechnung-2-2.pdf" && result[1].DateSource == "file-modified",
        "Bestehender Plan erhält gekennzeichnete Ersatzdaten ohne Zielkollision");
    Assert(result.All(e => e.Date == "2023-07-05") && File.Exists(first) && File.Exists(second)
        && await File.ReadAllTextAsync(Path.Combine(output, "Rechnungen", "20230705-Rechnung.pdf")) == "existing",
        "Datumsprüfung verändert weder Quelle noch bestehendes Archiv");
    Assert(!result[0].Reviewed, "Ergänztes Ersatzdatum setzt den Prüfstatus zurück");
    await service.SaveAsync(new EditRequest(0, "Bank", result[0].FileName, false));
    Assert((await service.SnapshotAsync()).Entries[0].DateSource == "file-modified", "Kategorieänderung behält Ersatzkennzeichnung");
    await service.SaveAsync(new EditRequest(0, "Bank", "20220101-Rechnung.pdf", false));
    Assert((await service.SnapshotAsync()).Entries[0].DateSource is null, "Manuell geändertes Datum entfernt Ersatzkennzeichnung");
    await ExpectError(() => service.ApplyAsync(false, beforeUpdate.PlanPath, beforeUpdate.PlanHash, true), "geändert");
    await ExpectError(() => service.FillMissingDatesAsync(beforeUpdate.PlanPath, beforeUpdate.PlanHash, true), "geändert");
    await ExpectError(() => service.DeletePlanAsync(path, beforeUpdate.PlanPath, beforeUpdate.PlanHash, true), "geändert");
    await ExpectError(() => service.StartAsync(new StartRequest(input, output, null, "test", 1, null,
        ExpectedPlanPath: beforeUpdate.PlanPath, ExpectedPlanHash: beforeUpdate.PlanHash, CheckExpectedPlan: true)), "geändert");
    Assert(File.Exists(path), "Veraltete Bestätigung darf keinen geänderten Plan löschen");

    string changedPath = Path.Combine(root, "fallback-changed-plan.json");
    await LocalStorage.WriteAsync(changedPath, new PlanDocument(1, input, output, "test", entries), create: true);
    var changed = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await changed.LoadAsync(changedPath);
    string before = await File.ReadAllTextAsync(changedPath);
    await File.WriteAllTextAsync(second, "changed");
    await ExpectError(() => changed.FillMissingDatesAsync(), "verändert");
    Assert(await File.ReadAllTextAsync(changedPath) == before,
        "Veränderte Quelle verhindert die gesamte Änderung des Plans");
}

static async Task TestDeletePlans(string root)
{
    string? previous = Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR");
    string data = Path.Combine(root, "delete-tests");
    Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", data);
    try
    {
        string input = Path.Combine(data, "input");
        string output = Path.Combine(data, "output");
        string plans = Path.Combine(data, "plans");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(plans);
        string source = Path.Combine(input, "scan.pdf");
        string archived = Path.Combine(output, "archiv.pdf");
        await File.WriteAllTextAsync(source, "original");
        await File.WriteAllTextAsync(archived, "archiv");
        string hash = await ArchivePlan.HashAsync(source);
        var entry = new PlanEntry(source, "Rechnungen", "20240101-Test.pdf", hash, null, "Test", 1, 1);
        var plan = new PlanDocument(1, input, output, "test", [entry]);
        var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
        string legacy = Path.Combine(plans, "plan-legacy.json");
        await LocalStorage.WriteAsync(legacy, plan, create: true);
        await service.DeletePlanAsync(legacy);
        Assert(!File.Exists(legacy) && !Directory.Exists(Path.Combine(data, "plan-references")),
            "Alter automatischer Plan kann ohne vorhandenes Verweisverzeichnis gelöscht werden");
        string first = Path.Combine(plans, "plan-first.json");
        string second = Path.Combine(plans, "plan-second.json");
        await LocalStorage.WriteAsync(first, plan, create: true);
        await LocalStorage.WriteAsync(second, plan, create: true);
        await AnalysisHistory.RegisterPlanAsync(first);
        await service.LoadAsync(first);
        await LocalStorage.WriteAsync(first, plan);
        await File.AppendAllTextAsync(first, " ");
        await ExpectError(() => service.DeletePlanAsync(first), "außerhalb");
        Assert(File.Exists(first), "Extern geänderter geladener Plan wird nicht gelöscht");
        await service.LoadAsync(first);
        await service.DeletePlanAsync(first);
        var snapshot = await service.SnapshotAsync();
        Assert(!File.Exists(first) && snapshot.State == "idle" && snapshot.PlanPath is null,
            "Geladener Plan wird gelöscht und aus dem Webzustand entfernt");
        Assert(File.Exists(source) && File.Exists(archived), "Löschen verändert keine Dokumente oder Archivdateien");
        Assert(!Directory.EnumerateFiles(Path.Combine(data, "plan-references"), "*.json").Any(),
            "Zum Plan gehörender Planverweis wird entfernt");
        Assert((await AnalysisHistory.LoadAsync()).Find(source, hash) == second,
            "Ein weiterer Plan verhindert weiterhin die erneute Analyse");
        await service.DeletePlanAsync(second);
        Assert((await AnalysisHistory.LoadAsync()).Find(source, hash) is null,
            "Ohne weitere Pläne kann die Datei erneut analysiert werden");

        string outside = Path.Combine(data, "plan-outside.json");
        await LocalStorage.WriteAsync(outside, plan, create: true);
        await ExpectError(() => service.DeletePlanAsync(outside), "automatisch gespeicherte");
        Assert(File.Exists(outside), "Nicht freigegebene Pfade werden nicht gelöscht");
        if (!OperatingSystem.IsWindows())
        {
            string link = Path.Combine(plans, "plan-link.json");
            File.CreateSymbolicLink(link, outside);
            await ExpectError(() => service.DeletePlanAsync(link), "Symbolische Links");
            Assert(File.Exists(outside) && File.Exists(link), "Symbolische Links werden abgelehnt");
        }

        string busyPlan = Path.Combine(plans, "plan-busy.json");
        await LocalStorage.WriteAsync(busyPlan, plan, create: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
            (_, _) => new BlockingAnalyzer(started, release));
        await busy.StartAsync(new StartRequest(input, output, Path.Combine(data, "active.json"), "test", 1, null, Reanalyze: true));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await ExpectError(() => busy.DeletePlanAsync(busyPlan), "bereits ein Vorgang");
        await ExpectError(() => busy.SaveCategoryAsync(new CategoryRequest("Neue Kategorie", null)), "bereits ein Vorgang");
        Assert(File.Exists(busyPlan), "Während einer Analyse wird kein Plan gelöscht");
        release.SetResult();
        Assert((await WaitForCompletion(busy)).State == "completed", "Testanalyse abgeschlossen");
    }
    finally { Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", previous); }
}

static async Task ExpectError(Func<Task> action, string text)
{
    try { await action(); }
    catch (Exception ex) when (ex.Message.Contains(text, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new Exception("Erwarteter Fehler blieb aus: " + text);
}

static async Task TestSkippedDocuments(string root)
{
    string input = Path.Combine(root, "input");
    string output = Path.Combine(root, "output");
    Directory.CreateDirectory(input);
    string source = Path.Combine(input, "scan.pdf");
    await File.WriteAllTextAsync(source, "test");
    string hash = await ArchivePlan.HashAsync(source);
    string originalPath = Path.Combine(root, "earlier-plan.json");
    var entry = new PlanEntry(source, "Rechnungen", "20240101-Test.pdf", hash, null, "Test", 1, 1);
    await LocalStorage.WriteAsync(originalPath, new PlanDocument(1, input, output, "test", [entry]), create: true);
    await AnalysisHistory.RegisterPlanAsync(originalPath);
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    string newPath = Path.Combine(root, "new-plan.json");
    await service.StartAsync(new StartRequest(input, output, newPath, "unbenutzt", 1, null));
    AnalysisSnapshot snapshot = await WaitForCompletion(service);
    Assert(snapshot.State == "completed" && snapshot.Processed == 1 && snapshot.Skipped == 1
        && snapshot.Entries.Count == 0 && snapshot.SkippedDocuments.Single().PlanPath == originalPath,
        "Webanalyse überspringt bekanntes Dokument ohne Modell und verweist auf den ursprünglichen Plan");
    var saved = await LocalStorage.ReadAsync<PlanDocument>(newPath);
    Assert(saved.SkippedDocuments?.Single().Sha256 == hash, "Übersprungene Dateien werden im Plan gespeichert");

    var restored = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance);
    await restored.LoadAsync(newPath);
    snapshot = await restored.SnapshotAsync();
    Assert(snapshot.Skipped == 1 && snapshot.SkippedDocuments.Single().Source == source,
        "Übersprungene Dateien bleiben nach dem Laden sichtbar");
    await restored.ResumeAsync();
    snapshot = await WaitForCompletion(restored);
    Assert(snapshot.State == "completed" && snapshot.Skipped == 1,
        "Fortsetzen prüft und speichert übersprungene Dateien erneut");

    int calls = 0;
    string brokenPlan = Path.Combine(root, "plans", "plan-broken.json");
    Directory.CreateDirectory(Path.GetDirectoryName(brokenPlan)!);
    await File.WriteAllTextAsync(brokenPlan, "{");
    var forced = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => calls++));
    string forcedPath = Path.Combine(root, "forced-plan.json");
    await forced.StartAsync(new StartRequest(input, output, forcedPath, "test", 1, null, Reanalyze: true));
    snapshot = await WaitForCompletion(forced);
    Assert(snapshot.State == "completed" && snapshot.Skipped == 0 && snapshot.Entries.Count == 1 && calls == 1,
        "Ausdrückliche Neuanalyse verarbeitet bekannte Dateien auch ohne lesbare Historie");
    File.Delete(brokenPlan);
    await File.WriteAllTextAsync(source, "geändert");
    await forced.ResumeAsync();
    snapshot = await WaitForCompletion(forced);
    Assert(snapshot.State == "completed" && snapshot.Entries.Count == 1 && calls == 2
        && snapshot.Entries.Single().Sha256 == await ArchivePlan.HashAsync(source),
        "Fortsetzen analysiert eine geänderte Quelldatei neu und ersetzt ihren alten Planeintrag");
    Assert((await LocalStorage.ReadAsync<PlanDocument>(originalPath)).Entries.Single().Sha256 == hash,
        "Der frühere Plan bleibt unverändert");

    await File.WriteAllTextAsync(source, "nochmals geändert");
    var changed = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => calls++));
    await changed.StartAsync(new StartRequest(input, output, Path.Combine(root, "changed-plan.json"), "test", 1, null));
    snapshot = await WaitForCompletion(changed);
    Assert(snapshot.State == "completed" && snapshot.Skipped == 0 && snapshot.Entries.Count == 1 && calls == 3,
        "Gleicher Dateiname mit veränderter Prüfsumme wird in einer neuen Analyse verarbeitet");
}

static async Task TestAnalysisLog(string root)
{
    string input = Path.Combine(root, "analysis-log-input");
    string output = Path.Combine(root, "analysis-log-output");
    Directory.CreateDirectory(input);
    string successful = Path.Combine(input, "ok.pdf");
    string failed = Path.Combine(input, "failed.pdf");
    await File.WriteAllTextAsync(successful, "success");
    await File.WriteAllTextAsync(failed, "failure");
    string path = Path.Combine(root, "analysis-log-plan.json");
    var service = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new FailingAnalyzer());
    await service.StartAsync(new StartRequest(input, output, path, "test", 1, null));
    AnalysisSnapshot snapshot = await WaitForCompletion(service);
    Assert(snapshot.Total == 2 && snapshot.Processed == 2 && snapshot.Entries.Count == 1
        && snapshot.Failed == 1 && snapshot.AnalysisFailures.Single().Source == failed
        && snapshot.AnalysisFailures.Single().Message.Contains("Testfehler"),
        "Analyseprotokoll unterscheidet erfolgreiche und fehlgeschlagene Dateien");
    var saved = await LocalStorage.ReadAsync<PlanDocument>(path);
    Assert(saved.AnalysisFiles?.Count == 2 && saved.AnalysisFailures?.Single().Source == failed,
        "Dateiliste und Fehler werden im Plan gespeichert");

    var restored = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => { }));
    await restored.LoadAsync(path);
    snapshot = await restored.SnapshotAsync();
    Assert(snapshot.Total == 2 && snapshot.Processed == 2 && snapshot.Failed == 1
        && snapshot.AnalysisFailures.Single().Source == failed, "Fehler bleiben nach erneutem Laden sichtbar");
    await restored.ResumeAsync();
    snapshot = await WaitForCompletion(restored);
    saved = await LocalStorage.ReadAsync<PlanDocument>(path);
    Assert(snapshot.Total == 2 && snapshot.Entries.Count == 2 && snapshot.Failed == 0
        && saved.AnalysisFailures is { Count: 0 }, "Erfolgreiches Fortsetzen entfernt den behobenen Fehler");

    string interrupted = Path.Combine(root, "analysis-log-interrupted.json");
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cancelling = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new BlockingAnalyzer(started, release));
    await cancelling.StartAsync(new StartRequest(input, output, interrupted, "test", 1, null, Reanalyze: true));
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await cancelling.CancelAsync();
    await WaitForCompletion(cancelling);
    await restored.LoadAsync(interrupted);
    snapshot = await restored.SnapshotAsync();
    Assert(snapshot.Total == 2 && snapshot.Processed == 0 && snapshot.AnalysisFiles?.Count == 2,
        "Nach Abbruch und erneutem Laden bleiben unbearbeitete Dateien erkennbar");

    string limitedPath = Path.Combine(root, "analysis-log-limited.json");
    var limited = new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance,
        (_, _) => new TestAnalyzer(() => { }));
    await limited.StartAsync(new StartRequest(input, output, limitedPath, "test", 1, 1, Reanalyze: true));
    snapshot = await WaitForCompletion(limited);
    await restored.LoadAsync(limitedPath);
    AnalysisSnapshot limitedRestored = await restored.SnapshotAsync();
    Assert(snapshot.Total == 1 && snapshot.LimitExcludedFiles?.Count == 1
        && limitedRestored.LimitExcludedFiles?.Single() == snapshot.LimitExcludedFiles.Single(),
        "Durch das Dokumentenlimit ausgelassene Dateien werden dauerhaft aufgeführt");
}

static async Task TestPhotoSorting(string root)
{
    string first = Path.Combine(root, "photo-input-one");
    string second = Path.Combine(root, "photo-input-two");
    string output = Path.Combine(root, "photo-output");
    Directory.CreateDirectory(first);
    Directory.CreateDirectory(second);
    Directory.CreateDirectory(output);
    byte[] prefix = Convert.FromHexString("FFD8FFE1004845786966000049492A0008000000010069870400010000001A00000000000000010003900200140000002C00000000000000");
    byte[] jpeg = [.. prefix, .. Encoding.ASCII.GetBytes("2021:05:06 10:11:12\0"), 0xff, 0xd9];
    string one = Path.Combine(first, "same.jpg");
    string two = Path.Combine(second, "same.jpg");
    string fallback = Path.Combine(first, "fallback.png");
    await File.WriteAllBytesAsync(one, jpeg);
    await File.WriteAllBytesAsync(two, jpeg);
    await File.WriteAllTextAsync(fallback, "not a valid image");
    File.SetLastWriteTime(fallback, new DateTime(2020, 3, 4, 12, 0, 0));
    var service = new PhotoService(NullLogger<PhotoService>.Instance);
    PhotoSnapshot started = await service.PreviewAsync(new PhotoPreviewRequest([first, second, first], output));
    Assert(started.State == "previewing" && started.PlanId is null && started.Total is null,
        "Fotovorschau startet im Hintergrund und zeigt zunächst die Suche an");
    PhotoSnapshot preview = await WaitForPhotoCompletion(service);
    Assert(preview.Entries.Count == 3 && preview.Entries.Count(entry => entry.Date == "2021-05-06") == 2
        && preview.Entries.Any(entry => entry.DateSource == "Aufnahmedatum (EXIF)")
        && preview.Entries.Any(entry => entry.Source == fallback && entry.Date == "2020-03-04" && entry.Warning is not null)
        && preview.PhotoCount == 3 && preview.VideoCount == 0
        && preview.Entries.Select(entry => entry.Destination).Distinct().Count() == 2,
        "Fotovorschau bevorzugt EXIF, zählt Fotos und lässt Namenskonflikte für den Hashvergleich offen");
    await service.PreviewAsync(new PhotoPreviewRequest([first], Path.Combine(first, "nested")));
    PhotoSnapshot invalid = await WaitForPhotoCompletion(service);
    Assert(invalid.State == "error" && invalid.Message!.Contains("Zielordner") && invalid.PlanId is null,
        "Fehler der Hintergrundvorschau werden im Status angezeigt");
    Directory.CreateDirectory(Path.Combine(first, "nested"));
    await service.PreviewAsync(new PhotoPreviewRequest([first], Path.Combine(first, "nested")));
    invalid = await WaitForPhotoCompletion(service);
    Assert(invalid.State == "error" && invalid.Message!.Contains("überschneiden") && invalid.PlanId is null,
        "Überlappende Ordner werden in der Hintergrundvorschau abgelehnt");
    await service.PreviewAsync(new PhotoPreviewRequest([first, second], output));
    preview = await WaitForPhotoCompletion(service);
    PhotoEntry collision = preview.Entries.Single(entry => entry.Source == one);
    Directory.CreateDirectory(Path.GetDirectoryName(collision.Destination)!);
    await File.WriteAllTextAsync(collision.Destination, "existing");
    await File.AppendAllTextAsync(two, "changed");
    await ExpectError(() => service.ApplyAsync(new PhotoApplyRequest("old-id", false)), "Vorschau");
    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, false));
    PhotoSnapshot result = await WaitForPhotoCompletion(service);
    Assert(result.Log.Count(item => item.Status == "skipped") == 0
        && result.Log.Count(item => item.Status == "failed") == 1
        && result.Log.Count(item => item.Status == "success") == 2
        && result.Log.Any(item => item.Destination.EndsWith("same_2.jpg", StringComparison.Ordinal))
        && await File.ReadAllTextAsync(collision.Destination) == "existing"
        && File.Exists(one) && File.Exists(two) && File.Exists(fallback),
        "Kopieren erhält unterschiedliche vorhandene Ziele, nummeriert die Kopie und erkennt Quelländerungen");

    string missingOutput = Path.Combine(root, "photo-missing-output");
    Directory.CreateDirectory(missingOutput);
    await service.PreviewAsync(new PhotoPreviewRequest([first], missingOutput));
    preview = await WaitForPhotoCompletion(service);
    Directory.Delete(missingOutput);
    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, true));
    result = await WaitForPhotoCompletion(service);
    Assert(result.Log.Count(item => item.Status == "failed") == 2
        && !Directory.Exists(missingOutput) && File.Exists(one) && File.Exists(fallback),
        "Ein nicht mehr verfügbarer Zielordner wird nicht neu erstellt und die Originale bleiben erhalten");

    string moveOutput = Path.Combine(root, "photo-move-output");
    Directory.CreateDirectory(moveOutput);
    await service.PreviewAsync(new PhotoPreviewRequest([first, second], moveOutput));
    preview = await WaitForPhotoCompletion(service);
    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, true));
    result = await WaitForPhotoCompletion(service);
    Assert(result.Log.Count(item => item.Status == "success") == 3
        && !File.Exists(one) && !File.Exists(two) && !File.Exists(fallback)
        && preview.Entries.All(entry => File.Exists(entry.Destination)),
        "Verschieben entfernt Quellen erst nach erfolgreicher Kopie");
}

static async Task TestVideoSorting(string root)
{
    string input = Path.Combine(root, "2026-08-08 WhatsApp");
    string output = Path.Combine(root, "video-output");
    Directory.CreateDirectory(input);
    Directory.CreateDirectory(output);
    string whatsapp = Path.Combine(input, "VID-20260807-WA0001.mp4");
    string folderDate = Path.Combine(input, "Empfangen.mp4");
    await File.WriteAllTextAsync(whatsapp, "synthetic video");
    await File.WriteAllTextAsync(folderDate, "synthetic video");
    File.SetLastWriteTime(whatsapp, new DateTime(2025, 1, 2, 12, 0, 0));
    File.SetLastWriteTime(folderDate, new DateTime(2025, 1, 2, 12, 0, 0));

    var service = new PhotoService(NullLogger<PhotoService>.Instance);
    await service.PreviewAsync(new PhotoPreviewRequest([input], output));
    PhotoSnapshot preview = await WaitForPhotoCompletion(service);
    PhotoEntry whatsappEntry = preview.Entries.Single(entry => entry.Source == whatsapp);
    PhotoEntry datedFolderEntry = preview.Entries.Single(entry => entry.Source == folderDate);
    Assert(preview.State == "ready" && preview.Entries.Count == 2
        && whatsappEntry.Date == "2026-08-07" && whatsappEntry.DateSource == "Datum im WhatsApp-Dateinamen"
        && datedFolderEntry.Date == "2026-08-08" && datedFolderEntry.DateSource == "Datum im Ordnernamen"
        && datedFolderEntry.Warning!.Contains("Sicherungsdatum", StringComparison.Ordinal),
        "Videos werden erkannt und WhatsApp-Datei- bzw. datierte Ordnernamen werden vor Änderungsdaten ausgewertet");

    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, false));
    PhotoSnapshot applied = await WaitForPhotoCompletion(service);
    Assert(applied.Log.Count(item => item.Status == "success") == 2
        && File.Exists(Path.Combine(output, "2026-08-07", Path.GetFileName(whatsapp)))
        && File.Exists(Path.Combine(output, "2026-08-08", Path.GetFileName(folderDate))),
        "Videos lassen sich nach erfolgreicher Vorschau kopieren");
}

static async Task TestMediaDuplicates(string root)
{
    string input = Path.Combine(root, "media-duplicates");
    string output = Path.Combine(root, "media-duplicates-output");
    Directory.CreateDirectory(output);
    foreach (string folder in new[] { "a", "b", "c" })
    {
        Directory.CreateDirectory(Path.Combine(input, folder));
        string file = Path.Combine(input, folder, "VID-20200102-WA0001.mp4");
        await File.WriteAllTextAsync(file, folder == "c" ? "different" : "same");
    }
    await File.WriteAllTextAsync(Path.Combine(input, "ignored.txt"), "ignored");
    await File.WriteAllTextAsync(Path.Combine(input, "photo.jpg"), "photo");
    var service = new PhotoService(NullLogger<PhotoService>.Instance);
    await service.PreviewAsync(new PhotoPreviewRequest([input, Path.Combine(input, "a")], output));
    var preview = await WaitForPhotoCompletion(service);
    Assert(preview.PhotoCount == 1 && preview.VideoCount == 3 && preview.IgnoredCount == 1
        && preview.Total == 4 && preview.CurrentSource is null,
        "Bestand zählt Fotos, Videos und andere Dateien ohne doppelte überlappende Quellen");
    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, false));
    var firstResult = await WaitForPhotoCompletion(service);
    Assert(firstResult.Log.Count(item => item.Status == "success") == 3
        && firstResult.Log.Count(item => item.Status == "skipped") == 1
        && Directory.GetFiles(Path.Combine(output, "2020-01-02")).Length == 2,
        "Namenskonflikte innerhalb desselben Laufs werden per Hash aufgelöst, identische Medien nur einmal kopiert");
    string numberedOutput = Path.Combine(output, "numbered");
    Directory.CreateDirectory(numberedOutput);
    await service.PreviewAsync(new PhotoPreviewRequest([input], numberedOutput));
    preview = await WaitForPhotoCompletion(service);
    string day = Path.Combine(numberedOutput, "2020-01-02");
    Directory.CreateDirectory(day);
    string name = "VID-20200102-WA0001";
    await File.WriteAllTextAsync(Path.Combine(day, name + ".mp4"), "existing");
    await File.WriteAllTextAsync(Path.Combine(day, name + "_2.mp4"), "same");
    await service.ApplyAsync(new PhotoApplyRequest(preview.PlanId, true));
    var result = await WaitForPhotoCompletion(service);
    Assert(result.State == "completed" && result.Processed == 4 && result.Total == 4
        && result.Log.Count(item => item.Status == "skipped") == 2
        && result.Log.Count(item => item.Status == "success") == 2
        && result.Log.Where(item => item.Status == "skipped").All(item => item.Destination.EndsWith("_2.mp4"))
        && await File.ReadAllTextAsync(Path.Combine(day, name + "_3.mp4")) == "different"
        && await File.ReadAllTextAsync(Path.Combine(day, name + ".mp4")) == "existing"
        && File.Exists(Path.Combine(input, "a", name + ".mp4"))
        && !File.Exists(Path.Combine(input, "c", name + ".mp4")),
        "Identische Hashes auch bei _2 werden übersprungen, unterschiedliche Inhalte als _3 verschoben; Duplikatquellen bleiben");
}

static async Task TestVideoMetadata(string root)
{
    string video = Path.Combine(root, "metadata-video.mp4");
    await RunTestProcess("ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
        "color=c=black:s=16x16:d=0.1", "-c:v", "mpeg4", "-metadata",
        "creation_time=2020-04-05T12:00:00Z", "-movflags", "use_metadata_tags", "-y", video);
    var (date, source, _) = PhotoService.ReadDate(video);
    Assert(date == new DateOnly(2020, 4, 5) && source == "Erstellungsdatum (Video-Container)",
        $"Eingebettetes QuickTime-Datum wird vor Ersatzdaten verwendet (erhalten: {date:yyyy-MM-dd}, {source})");

    string whatsapp = Path.Combine(root, "VID-20200406-WA0001.mp4");
    File.Copy(video, whatsapp);
    var (whatsappDate, whatsappSource, _) = PhotoService.ReadDate(whatsapp);
    Assert(whatsappDate == new DateOnly(2020, 4, 6) && whatsappSource == "Datum im WhatsApp-Dateinamen",
        "WhatsApp-Datum hat Vorrang vor einem abweichenden Video-Containerdatum");
}

static async Task TestGallery(string root)
{
    string archive = Path.Combine(root, "gallery-archive");
    foreach (string day in new[] { "2024-02-01", "2023-12-31", "2024-03-15" })
        Directory.CreateDirectory(Path.Combine(archive, day));
    for (int i = 0; i < 25; i++)
        await File.WriteAllTextAsync(Path.Combine(archive, "2024-02-01", $"photo-{i:D2}.jpg"), "photo");
    await File.WriteAllTextAsync(Path.Combine(archive, "2023-12-31", "video.mp4"), "video");
    await File.WriteAllTextAsync(Path.Combine(archive, "2024-03-15", "video.webm"), "video");
    await File.WriteAllTextAsync(Path.Combine(archive, "undated.png"), "photo");
    await File.WriteAllTextAsync(Path.Combine(archive, "ignore.txt"), "not media");
    var gallery = new GalleryService();
    GalleryPage first = await gallery.LoadAsync(archive);
    Assert(first.Total == 28 && first.PhotoCount == 26 && first.VideoCount == 2 && first.UndatedCount == 1
        && first.Items.Count == 24 && first.PageCount == 2 && first.Items[0].Date == "2024-03-15"
        && first.Years.SequenceEqual(new[] { 2024, 2023 }),
        "Galerie zählt das Archiv, sortiert nach Tagesordnerdaten und liefert höchstens 24 Einträge");
    var second = gallery.List(first.IndexId, 2);
    Assert(second.Items.Count == 4 && second.Items.Last().Date is null
        && first.Items.Select(item => item.Id).Intersect(second.Items.Select(item => item.Id)).Count() == 0,
        "Galerieseiten überlappen nicht; undatierte Dateien stehen zuletzt");
    Assert(gallery.List(first.IndexId, year: 2024, month: 2, from: "2024-02-01", to: "2024-02-01", kind: "photos").Matching == 25
        && gallery.List(first.IndexId, kind: "videos", order: "oldest").Items[0].Date == "2023-12-31"
        && gallery.List(first.IndexId, from: "2024-02-02", to: "2024-03-14").Matching == 0,
        "Jahr, Monat, inklusive Datumsgrenzen und Medientyp lassen sich kombinieren; leere Ergebnisse bleiben leer");
    await ExpectError(() => Task.FromResult(gallery.List(first.IndexId, from: "2024-02-30")), "gültiges Datum");
    await ExpectError(() => Task.FromResult(gallery.List(first.IndexId, from: "2024-03-01", to: "2024-01-01")), "Startdatum");
    await ExpectError(() => Task.FromResult(gallery.List(first.IndexId, month: 13)), "Filter");
    await ExpectError(() => gallery.MediaAsync(first.IndexId, -1, "original"), "gefunden");
    GalleryItem photo = first.Items.First(item => !item.IsVideo);
    var original = await gallery.MediaAsync(first.IndexId, photo.Id, "original");
    Assert(original.ContentType == "image/jpeg" && await File.ReadAllTextAsync(original.Path) == "photo",
        "Galerie liefert unveränderte Originale nur über IDs aus dem geladenen Archiv");
    await ExpectError(() => gallery.MediaAsync(first.IndexId, photo.Id, "video"), "Ungültige");
    using var services = new ServiceCollection().AddSingleton(gallery)
        .AddSingleton(new AnalysisService(new LearningStore(), new TestLifetime(), NullLogger<AnalysisService>.Instance))
        .BuildServiceProvider();
    var page = new AnalyseDocs.Web.Pages.IndexModel(services)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    var mediaResponse = await page.OnGetGalleryMediaAsync(first.IndexId, photo.Id);
    Assert(mediaResponse is FileStreamResult { EnableRangeProcessing: true, ContentType: "image/jpeg" },
        "Medienhandler aktiviert HTTP-Range für Vorschau und Videowiedergabe");
    if (mediaResponse is FileStreamResult stream) await stream.FileStream.DisposeAsync();
    await File.AppendAllTextAsync(original.Path, "changed");
    await ExpectError(() => gallery.MediaAsync(first.IndexId, photo.Id, "original"), "verändert");
    string added = Path.Combine(archive, "2024-02-01", "added.jpg");
    await File.WriteAllTextAsync(added, "new photo");
    GalleryPage reused = await gallery.LoadAsync(archive, reuse: true);
    Assert(reused.IndexId == first.IndexId && reused.Total == 28,
        "Erneutes Öffnen verwendet den vorhandenen Index ohne erneutes Einlesen");
    var reloaded = await gallery.LoadAsync(archive);
    Assert(reloaded.IndexId != first.IndexId && reloaded.Total == 29,
        "Ausdrückliches Neuladen liest Änderungen am Archiv ein");
    await ExpectError(() => Task.FromResult(gallery.List(first.IndexId)), "neu geladen");
    File.Delete(added);
    reloaded = await gallery.LoadAsync(archive);
    var concurrentGallery = new GalleryService();
    GalleryPage[] concurrent = await Task.WhenAll(concurrentGallery.LoadAsync(archive, reuse: true),
        concurrentGallery.LoadAsync(archive, reuse: true));
    Assert(concurrent[0].IndexId == concurrent[1].IndexId && concurrent[0].Total == 28,
        "Gleichzeitiges Öffnen desselben Archivs teilt sich einen Index");
    GalleryPage differentArchive = await concurrentGallery.LoadAsync(Path.Combine(archive, "2023-12-31"), reuse: true);
    Assert(differentArchive.IndexId != concurrent[0].IndexId && differentArchive.Total == 1,
        "Ein anderer Archivordner verwendet keinen fremden Index");
    if (OperatingSystem.IsLinux())
    {
        string outside = Path.Combine(root, "gallery-outside.jpg");
        await File.WriteAllTextAsync(outside, "outside");
        string outsideDirectory = Path.Combine(root, "gallery-outside-directory");
        Directory.CreateDirectory(outsideDirectory);
        await File.WriteAllTextAsync(Path.Combine(outsideDirectory, "outside.jpg"), "outside");
        Directory.CreateSymbolicLink(Path.Combine(archive, "linked-directory"), outsideDirectory);
        Directory.CreateSymbolicLink(Path.Combine(archive, "2024-02-01", "linked-directory"), outsideDirectory);
        File.Delete(original.Path);
        File.CreateSymbolicLink(original.Path, outside);
        GalleryItem indexed = reloaded.Items.Single(item => item.RelativePath == photo.RelativePath);
        await ExpectError(() => gallery.MediaAsync(reloaded.IndexId, indexed.Id, "original"), "symbol");
        var withoutLinks = await gallery.LoadAsync(archive);
        Assert(withoutLinks.Total == 27, "Galerie ignoriert symbolische Links und liefert keine nachträglich eingeschleusten Ziele");
    }
    await ExpectError(() => gallery.LoadAsync(Path.Combine(root, "gallery-missing")), "existiert nicht");
}

static async Task TestGalleryPreviews(string root)
{
    string archive = Path.Combine(root, "gallery-real", "2024-01-02");
    Directory.CreateDirectory(archive);
    string image = Path.Combine(archive, "image.png");
    string video = Path.Combine(archive, "clip.avi");
    await RunTestProcess("ffmpeg", "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi",
        "-i", "color=c=blue:s=80x60", "-frames:v", "1", "-threads", "1", image);
    await RunTestProcess("ffmpeg", "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi",
        "-i", "color=c=green:s=80x60:r=10", "-t", "0.4", "-threads", "1", "-c:v", "mpeg4", video);
    var gallery = new GalleryService();
    var loaded = await gallery.LoadAsync(Path.GetDirectoryName(archive));
    GalleryItem photo = loaded.Items.Single(item => !item.IsVideo), movie = loaded.Items.Single(item => item.IsVideo);
    string imageHash = await ArchivePlan.HashAsync(image), videoHash = await ArchivePlan.HashAsync(video);
    GalleryFile[] previews = await Task.WhenAll(gallery.MediaAsync(loaded.IndexId, photo.Id, "thumbnail"),
        gallery.MediaAsync(loaded.IndexId, photo.Id, "thumbnail"), gallery.MediaAsync(loaded.IndexId, movie.Id, "thumbnail"));
    Assert(previews[0].Path == previews[1].Path && previews.All(file => file.ContentType == "image/jpeg")
        && (await File.ReadAllBytesAsync(previews[0].Path)).AsSpan().StartsWith(new byte[] { 0xff, 0xd8 }),
        "Echte Bild- und Videothumbnails werden lokal erstellt und parallele identische Anfragen nutzen denselben Cache");
    var compatible = await gallery.MediaAsync(loaded.IndexId, movie.Id, "video");
    string codec = await RunTestProcess("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
        "stream=codec_name,pix_fmt", "-of", "default=noprint_wrappers=1", compatible.Path);
    Assert(compatible.ContentType == "video/mp4" && codec.Contains("h264") && codec.Contains("yuv420p")
        && await ArchivePlan.HashAsync(image) == imageHash && await ArchivePlan.HashAsync(video) == videoHash,
        "AVI wird für den Browser in H.264-MP4 umgewandelt, Originale bleiben unverändert");
    string broken = Path.Combine(archive, "broken.jpg");
    await File.WriteAllTextAsync(broken, "not an image");
    loaded = await gallery.LoadAsync(Path.GetDirectoryName(archive));
    await ExpectError(() => gallery.MediaAsync(loaded.IndexId, loaded.Items.Single(item => item.Name == "broken.jpg").Id, "thumbnail"),
        "konnte nicht");
    Assert(!Directory.EnumerateFiles(Path.Combine(root, "gallery-cache"), ".*").Any(),
        "Fehlgeschlagene Vorschauerstellung hinterlässt keine temporären Cachedateien");
}

static async Task TestGalleryReject(string root)
{
    string archive = Path.Combine(root, "gallery-reject");
    string firstDay = Path.Combine(archive, "2024-01-01");
    string secondDay = Path.Combine(archive, "2024-02-02");
    string rejected = Path.Combine(archive, "0000-00-00");
    Directory.CreateDirectory(firstDay);
    Directory.CreateDirectory(secondDay);
    Directory.CreateDirectory(rejected);
    string first = Path.Combine(firstDay, "same.jpg"), second = Path.Combine(secondDay, "same.jpg");
    await File.WriteAllTextAsync(first, "first photo");
    await File.WriteAllTextAsync(second, "second photo");
    await File.WriteAllTextAsync(Path.Combine(secondDay, "video.mp4"), "video");
    await File.WriteAllTextAsync(Path.Combine(rejected, "same.jpg"), "already rejected");
    await File.WriteAllTextAsync(Path.Combine(rejected, "same_2.jpg"), "also retained");
    var gallery = new GalleryService();
    var loaded = await gallery.LoadAsync(archive);
    Assert(loaded.Total == 3 && loaded.PhotoCount == 2,
        "Aussortierte Dateien werden beim Einlesen nicht in der normalen Galerie aufgeführt");
    GalleryItem photo = loaded.Items.Single(item => item.RelativePath == Path.GetRelativePath(archive, second));
    string hash = await ArchivePlan.HashAsync(second);
    await ExpectError(() => gallery.RejectAsync(new(loaded.IndexId, photo.Id, Month: 13)), "Filter");
    Assert(File.Exists(second) && Directory.GetFiles(rejected).Length == 2, "Ungültige Aussortierfilter verändern keine Datei");
    var result = await gallery.RejectAsync(new(loaded.IndexId, photo.Id, Year: 2024, Month: 2, Kind: "photos"));
    Assert(result.Destination == Path.Combine(rejected, "same_3.jpg") && !File.Exists(second)
        && await ArchivePlan.HashAsync(result.Destination) == hash
        && await File.ReadAllTextAsync(Path.Combine(rejected, "same.jpg")) == "already rejected"
        && await File.ReadAllTextAsync(Path.Combine(rejected, "same_2.jpg")) == "also retained"
        && File.Exists(first) && result.Gallery.Total == 2 && result.Gallery.Matching == 0,
        "Aussortieren verschiebt nur das gewählte Foto im gewählten Archiv, erhält Namenskonflikte und aktualisiert gefilterte Treffer");
    await ExpectError(() => gallery.RejectAsync(new(loaded.IndexId, photo.Id)), "neu geladen");
    Assert(Directory.GetFiles(rejected).Length == 3, "Doppelte Aussortieranfragen verschieben nicht versehentlich ein anderes Foto");
    loaded = await gallery.LoadAsync(archive);
    Assert(loaded.Total == 2, "Aussortierte Fotos bleiben nach erneutem Laden ausgeblendet");
    GalleryItem video = loaded.Items.Single(item => item.IsVideo);
    await ExpectError(() => gallery.RejectAsync(new(loaded.IndexId, video.Id)), "nur Fotos");
    var changed = loaded.Items.Single(item => !item.IsVideo);
    await File.AppendAllTextAsync(first, "changed");
    await ExpectError(() => gallery.RejectAsync(new(loaded.IndexId, changed.Id)), "verändert");
    Assert(File.Exists(first), "Veränderte Fotos und Videos werden nicht durch die Aussortieraktion verschoben");

    string paged = Path.Combine(root, "gallery-reject-pages");
    Directory.CreateDirectory(Path.Combine(paged, "2024-05-06"));
    for (int i = 0; i < 25; i++)
        await File.WriteAllTextAsync(Path.Combine(paged, "2024-05-06", $"{i:D2}.png"), "photo");
    loaded = await gallery.LoadAsync(paged);
    var lastPage = gallery.List(loaded.IndexId, 2);
    result = await gallery.RejectAsync(new(loaded.IndexId, lastPage.Items.Single().Id, PageNumber: 2));
    Assert(result.Gallery.Page == 1 && result.Gallery.PageCount == 1 && result.Gallery.Items.Count == 24
        && result.Gallery.Matching == 24, "Aussortieren des letzten Fotos einer Seite wechselt auf die gültige vorherige Seite");

    string single = Path.Combine(root, "gallery-reject-last");
    Directory.CreateDirectory(single);
    await File.WriteAllTextAsync(Path.Combine(single, "only.jpg"), "last photo");
    loaded = await gallery.LoadAsync(single);
    result = await gallery.RejectAsync(new(loaded.IndexId, loaded.Items.Single().Id));
    Assert(result.Gallery.Total == 0 && result.Gallery.Items.Count == 0
        && File.Exists(Path.Combine(single, "0000-00-00", "only.jpg")), "Auch das letzte Foto bleibt im Archiv erhalten, bei leerer Galerie");
    if (OperatingSystem.IsLinux())
    {
        string blocked = Path.Combine(root, "gallery-reject-link"), outside = Path.Combine(root, "gallery-reject-outside");
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(blocked, "photo.jpg"), "photo");
        Directory.CreateSymbolicLink(Path.Combine(blocked, "0000-00-00"), outside);
        loaded = await gallery.LoadAsync(blocked);
        await ExpectError(() => gallery.RejectAsync(new(loaded.IndexId, loaded.Items.Single().Id)), "symbol");
        Assert(File.Exists(Path.Combine(blocked, "photo.jpg")) && !Directory.EnumerateFileSystemEntries(outside).Any(),
            "Ein symbolischer Aussortierordner darf keine Fotos außerhalb des gewählten Archivs verschieben");
    }
}

static async Task<PhotoSnapshot> WaitForPhotoCompletion(PhotoService service)
{
    for (int i = 0; i < 500; i++)
    {
        PhotoSnapshot snapshot = await service.SnapshotAsync();
        if (snapshot.State is not ("applying" or "previewing")) return snapshot;
        await Task.Delay(20);
    }
    throw new Exception("Fotosortierung wurde nicht rechtzeitig abgeschlossen.");
}

static async Task<AnalysisSnapshot> WaitForCompletion(AnalysisService service)
{
    for (int i = 0; i < 200; i++)
    {
        AnalysisSnapshot snapshot = await service.SnapshotAsync();
        if (snapshot.State is not ("running" or "cancelling")) return snapshot;
        await Task.Delay(20);
    }
    throw new Exception("Webanalyse wurde nicht rechtzeitig abgeschlossen.");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception($"Test fehlgeschlagen: {message}");
}

static void TestAccessPolicy()
{
    var local = new AccessPolicy(null, null);
    Assert(local.IsAllowed(IPAddress.Loopback, "127.0.0.1") && local.IsAllowed(IPAddress.IPv6Loopback, "localhost")
        && local.IsAllowed(IPAddress.Parse("::ffff:127.0.0.1"), "localhost"), "Loopback bleibt ohne Konfiguration erlaubt");
    Assert(!local.IsAllowed(IPAddress.Loopback, "evil.example") && !local.IsAllowed(IPAddress.Parse("192.168.178.5"), "127.0.0.1")
        && !local.IsAllowed(null, "localhost"), "Ohne Konfiguration bleiben fremde Hosts und Adressen gesperrt");

    var lan = new AccessPolicy("192.168.178.0/24, 10.0.0.7", "192.168.178.141;llm.fritz.box");
    Assert(lan.IsAllowed(IPAddress.Parse("192.168.178.5"), "192.168.178.141") && lan.IsAllowed(IPAddress.Parse("10.0.0.7"), "LLM.fritz.box")
        && lan.IsAllowed(IPAddress.Parse("::ffff:192.168.178.9"), "llm.fritz.box"), "Erlaubte Netze mit erwartetem Host-Header werden akzeptiert");
    Assert(!lan.IsAllowed(IPAddress.Parse("192.168.178.5"), "127.0.0.1") && !lan.IsAllowed(IPAddress.Parse("192.168.178.5"), "evil.example"),
        "Fremder Host-Header wird trotz erlaubtem Netz abgelehnt (DNS-Rebinding)");
    Assert(!lan.IsAllowed(IPAddress.Parse("192.168.179.5"), "192.168.178.141") && !lan.IsAllowed(IPAddress.Parse("10.0.0.8"), "llm.fritz.box"),
        "Adressen außerhalb der erlaubten Netze bleiben gesperrt");
    Assert(lan.IsAllowed(IPAddress.Loopback, "localhost"), "Loopback bleibt zusätzlich erlaubt");
    Assert(lan.AllowedNetworks.Count == 2, "Konfigurierte Netze werden gemeldet");

    bool rejected = false;
    try { _ = new AccessPolicy("192.168.178.0/24", ""); } catch (InvalidOperationException) { rejected = true; }
    Assert(rejected, "Netze ohne erlaubte Hosts werden abgelehnt");
    rejected = false;
    try { _ = new AccessPolicy("nicht-ein-netz", "llm"); } catch (InvalidOperationException) { rejected = true; }
    Assert(rejected, "Ungültige Netzangaben werden abgelehnt");
}

sealed class TestLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;
    public CancellationToken ApplicationStopping => CancellationToken.None;
    public CancellationToken ApplicationStopped => CancellationToken.None;
    public void StopApplication() { }
}

sealed class WordModelHandler : HttpMessageHandler
{
    public string? RequestText { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestText = await request.Content!.ReadAsStringAsync(cancellationToken);
        string content = JsonSerializer.Serialize(new
        {
            date = "2024-01-01", title = "Rechnung Test", category = "Rechnungen", categorySuggestion = (string?)null,
            taxSuggested = false, taxReason = (string?)null, reason = "Rechnung"
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { message = new { content } }), Encoding.UTF8, "application/json")
        };
    }
}

sealed class TestAnalyzer(Action analyzed, bool? taxSuggested = null) : IDocumentAnalyzer
{
    public Task CheckModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<Analysis> AnalyzeAsync(string file, string? sourceFolder, CancellationToken cancellationToken = default)
    {
        analyzed();
        return Task.FromResult(new Analysis("2024-01-01", "Rechnung Test", "Rechnungen", "Test", 1, 1,
            TaxSuggested: taxSuggested, TaxReason: taxSuggested == true ? "Nachweis" : null));
    }

    public void Dispose() { }
}

sealed class FailingAnalyzer : IDocumentAnalyzer
{
    public Task CheckModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<Analysis> AnalyzeAsync(string file, string? sourceFolder, CancellationToken cancellationToken = default)
    {
        if (Path.GetFileName(file) == "failed.pdf") throw new IOException("Testfehler");
        return Task.FromResult(new Analysis("2024-01-01", "Rechnung Test", "Rechnungen", "Test", 1, 1));
    }
    public void Dispose() { }
}

sealed class BlockingAnalyzer(TaskCompletionSource started, TaskCompletionSource release) : IDocumentAnalyzer
{
    public Task CheckModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public async Task<Analysis> AnalyzeAsync(string file, string? sourceFolder, CancellationToken cancellationToken = default)
    {
        started.SetResult();
        await release.Task.WaitAsync(cancellationToken);
        return new Analysis("2024-01-01", "Rechnung Test", "Rechnungen", "Test", 1, 1);
    }
    public void Dispose() { }
}
