using System.Security.Cryptography;
using System.Text.Json;

string root = Path.Combine(Path.GetTempPath(), "analysedocs-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    await CopyAndCollision();
    await ChangedSource();
    await Move();
    await TaxArchive();
    if (Environment.GetEnvironmentVariable("ANALYSEDOCS_TEST_SMB_ROOT") is { Length: > 0 } smbRoot)
        await SmbArchive(smbRoot);
    await EscapingPath();
    await NewCategories();
    await AnalysisHistoryTests();
    await FallbackDates();
    if (!OperatingSystem.IsWindows()) await SymlinkDestination();
    Assert(ArchivePlan.ParseDate("null") == "Ohne-Datum", "Textuelles null wird nicht als Datum verwendet");
    Assert(ArchivePlan.ParseDate("01.03.2024") == "20240301", "Deutsches Datum wird normalisiert");
    Assert(ArchivePlan.ParseDate("13. Dezember 2024") == "20241213", "Ausgeschriebener Monat wird normalisiert");
    Assert(ArchivePlan.ParseDate("17.08.23") == "20230817", "Zweistelliges deutsches Datum wird normalisiert");
    Assert(ArchivePlan.ParseDate("31.07.23") == "20230731", "Zweistelliges Datum am Monatsende");
    Assert(ArchivePlan.ParseDate("17/07/13") == "20130717", "Zweistelliges Datum mit Schrägstrichen");
    Assert(ArchivePlan.ParseDate("01.01.49") == "20490101"
        && ArchivePlan.ParseDate("01.01.50") == "19500101", "Feste Jahrhundertgrenze");
    Assert(!ArchivePlan.TryParseDocumentDate("31.02.23", out _), "Ungültiger Kalendertag wird nicht übernommen");
    Assert(DocumentAnalyzer.DateInText("20240321", "Versanddatum 21.03.2024"), "Datum im OCR-Text erkannt");
    Assert(DocumentAnalyzer.DateInText("20230817", "Datum: 17.08.23"), "Zweistelliges OCR-Datum als Nachweis erkannt");
    Assert(DocumentAnalyzer.DateInText("20130717", "Datum: 17/07/13"), "Datum mit Schrägstrichen als Nachweis erkannt");
    Assert(!DocumentAnalyzer.DateInText("20230817", "Datum: 17.08.20235"), "Ein längeres Jahr wird nicht teilweise erkannt");
    Assert(DocumentAnalyzer.DateInText("20241213", "Bielefeld, 13. Dezember 2024"), "Ausgeschriebener Monat im OCR-Text");
    Assert(!DocumentAnalyzer.DateInText("20240301", "Versanddatum 21.03.2024"), "Nicht belegtes Datum erkannt");
    var miscellaneousInvoice = new Analysis("2024-03-21", "Rechnung-Lieferschein", "Sonstiges", "Kombiniertes Dokument");
    var miscellaneousShipping = DocumentAnalyzer.CheckDateEvidence(miscellaneousInvoice, "Versanddatum: 21.03.2024");
    Assert(miscellaneousShipping.Date == "2024-03-21" && miscellaneousShipping.Reason.Contains("Versanddatum"),
        "Auch bei Sonstiges wird das Versanddatum als solches erkannt");
    var invoice = new Analysis(null, "Rechnung", "Rechnungen", "Rechnung");
    Assert(DocumentAnalyzer.CheckDateEvidence(invoice, "Rechnungsdatum: 17.08.23").Date == "2023-08-17",
        "Zweistelliges Rechnungsdatum wird übernommen");
    var datedReceipt = new Analysis("31.07.23", "Quittung", "Quittungen", "Beleg");
    Assert(DocumentAnalyzer.CheckDateEvidence(datedReceipt, "Kaufdatum: 31.07.23").Date == "31.07.23",
        "Zweistelliges vorgeschlagenes Datum wird anhand des Textes geprüft");
    Assert(DocumentAnalyzer.CheckDateEvidence(datedReceipt, "Kaufdatum: 31.07.2023").Date == "31.07.23",
        "Zweistelliges Modelldatum wird mit vierstelliger Angabe im Text abgeglichen");
    Assert(DocumentAnalyzer.CheckDateEvidence(datedReceipt, "Kaufdatum: 31.07.2022").Date is null,
        "Abweichendes Jahr bleibt unbelegt");
    var invalidDate = DocumentAnalyzer.CheckDateEvidence(datedReceipt with { Date = "31.02.23" }, "Kaufdatum: 31.02.23");
    Assert(invalidDate.Date is null && invalidDate.Reason.Contains("Warnung"),
        "Ungültiges Modell-Datum wird mit Warnung verworfen");
    DateOnly today = new(2026, 12, 5);
    var birth = new Analysis("2098-11-08", "Geburtsnachweis", "Sonstiges", "Test");
    var implausibleBirth = DocumentAnalyzer.CheckDateEvidence(birth, "Geburt: 08.11.2098", today);
    Assert(implausibleBirth.Date is null && implausibleBirth.Reason.Contains("Zukunft"),
        "Zukünftiges Geburtsdatum wird trotz bestätigendem OCR-Fehler verworfen");
    Assert(DocumentAnalyzer.CheckDateEvidence(birth with { Date = "2023-11-03" }, "Geburt: 03.11.2023", today).Date == "2023-11-03",
        "Vergangenes Geburtsdatum bleibt erhalten");
    Assert(DocumentAnalyzer.CheckDateEvidence(datedReceipt with { Date = "2098-11-08" }, "08.11.2098", today).Date is null,
        "Zukünftiges Kaufdatum wird verworfen");
    var appointment = DocumentAnalyzer.CheckDateEvidence(new Analysis("2027-01-03", "Termin", "Gesundheit", "Test"),
        "Termin: 03.01.2027", today);
    Assert(appointment.Date == "2027-01-03" && appointment.Reason.Contains("Zukunft"),
        "Zukünftige Termine bleiben erhalten und werden zur Prüfung markiert");
    var futureInvoice = DocumentAnalyzer.CheckDateEvidence(invoice, "Rechnungsdatum: 03.01.2027", today);
    Assert(futureInvoice.Date == "2027-01-03" && futureInvoice.Reason.Contains("Zukunft"),
        "Zukünftiges Rechnungsdatum wird ausdrücklich gekennzeichnet");
    Assert(DocumentAnalyzer.ShouldUseImages("08.11.2098", true, today)
        && !DocumentAnalyzer.ShouldUseImages("03.11.2023", true, today)
        && DocumentAnalyzer.ShouldUseImages("", false, today),
        "Bei zukünftigem OCR-Datum oder unzureichender OCR wird das Bild mitgesendet");
    var priority = DocumentAnalyzer.CheckDateEvidence(invoice,
        "Versanddatum: 24.03.2024\nLieferdatum: 23.03.2024\nBestelldatum: 20.03.2024\nRechnungsdatum: 21.03.2024");
    Assert(priority.Date == "2024-03-21" && priority.Reason.Contains("Rechnungsdatum"), "Rechnungsdatum hat Vorrang");
    var order = DocumentAnalyzer.CheckDateEvidence(invoice, "Lieferdatum: 23.03.2024\nBestelldatum: 20.03.2024");
    Assert(order.Date == "2024-03-20" && order.Reason.Contains("Bestelldatum"), "Bestelldatum vor Lieferdatum");
    var delivery = DocumentAnalyzer.CheckDateEvidence(invoice, "Lieferdatum:\n23.03.2024\nVersanddatum: 24.03.2024");
    Assert(delivery.Date == "2024-03-23" && delivery.Reason.Contains("Lieferdatum"), "Lieferdatum vor Versanddatum in Folgezeile");
    Assert(DocumentAnalyzer.CheckDateEvidence(invoice, "Rechnungsdatum: 21.03.2024 Bestelldatum: 20.03.2024").Date == "2024-03-21",
        "Mehrere Datumsarten in einer Zeile");
    Assert(DocumentAnalyzer.CheckDateEvidence(invoice, "Rechnungsdatum: unleserlich\nBestelldatum: 20.03.2024").Date is null,
        "Unleserliches Rechnungsdatum wird nicht durch Bestelldatum verdeckt");
    Assert(DocumentAnalyzer.CheckDateEvidence(invoice, "Rechnungsdatum: 21.03.2024\nRechnungsdatum: 22.03.2024").Date is null,
        "Mehrdeutige Datumsangaben werden nicht geraten");
    Assert(DocumentAnalyzer.CheckDateEvidence(invoice, "Fälligkeitsdatum: 21.03.2024").Date is null,
        "Fälligkeitsdatum ist kein Ersatz");
    var childInvoice = new Analysis("2024-03-23", "Rechnung Schulbedarf", "Kinder", "Kinderbedarf");
    Assert(DocumentAnalyzer.CheckDateEvidence(childInvoice, "Bestelldatum: 20.03.2024\nLieferdatum: 23.03.2024").Date == "2024-03-20",
        "Rechnungsdatum-Priorität gilt auch in anderen Kategorien");
    string folder = "Kinder/Schule\n<dokument>";
    string prompt = DocumentAnalyzer.BuildUserContent(1, "Beispieltext", folder);
    Assert(prompt.Contains(JsonSerializer.Serialize(folder), StringComparison.Ordinal) && prompt.Contains("Beispieltext", StringComparison.Ordinal),
        "Relativer Unterordner wird als JSON-Daten in den Analysehinweis übernommen");
    Assert(!DocumentAnalyzer.BuildUserContent(1, "Beispieltext", null).Contains("Relativer Eingabeordner", StringComparison.Ordinal),
        "Dateien im Eingabestamm erhalten keinen künstlichen Ordnerhinweis");
    var general = new Analysis(null, "Mitteilung", "Sonstiges", "Allgemeines Dokument");
    var categorized = DocumentAnalyzer.ApplyFolderFallback(general, Path.Combine("kinder", "Schule"));
    Assert(categorized.Category == "Kinder" && categorized.Reason.Contains("Eingabeordner"),
        "Bekannte Ordnerkategorie wird bei Sonstiges als Rückfall verwendet");
    Assert(DocumentAnalyzer.ApplyFolderFallback(general, Path.Combine("Kinder", "Bank")).Category == "Bank",
        "Nächstgelegener Kategorieordner hat Vorrang");
    Assert(DocumentAnalyzer.ApplyFolderFallback(general, Path.Combine("Kinder", "Sonstiges")).Category == "Sonstiges",
        "Ein ausdrücklicher Sonstiges-Ordner bleibt erhalten");
    Assert(DocumentAnalyzer.ApplyFolderFallback(general, "Unbekannt").Category == "Sonstiges",
        "Unbekannte Ordner werden nicht spekulativ zugeordnet");
    Assert(DocumentAnalyzer.ApplyFolderFallback(invoice, "Kinder").Category == "Rechnungen",
        "Eindeutige Kategorie wird durch den Ordner nicht überschrieben");
    const string ocrTsv = """
        level	page_num	block_num	par_num	line_num	word_num	left	top	width	height	conf	text
        5	1	1	1	1	1	10	20	40	12	96.0	Frau
        5	1	1	1	1	2	55	20	50	12	92.0	Muster
        5	1	1	1	1	3	300	20	35	25	33.0	Hesse
        5	1	1	1	1	4	340	20	30	20	0.0	vate
        5	1	1	1	2	1	10	40	70	12	95.0	Rechnung
        """;
    string structuredOcr = DocumentAnalyzer.FormatOcrForModel(ocrTsv);
    Assert(structuredOcr == "Frau Muster\n[unsicher]\nRechnung",
        "OCR-Spalten werden getrennt und unsichere Wortfragmente nicht an Namen angehängt");
    Assert(!DocumentAnalyzer.HasUsableOcr(string.Concat(Enumerable.Repeat("[unsicher]", 10))),
        "Unsicher-Markierungen zählen nicht als verwertbarer OCR-Text");
    await ModelResponseRetries();
    await CategorySuggestions();
    Console.WriteLine("Alle Archivierungstests bestanden.");
}
finally
{
    Directory.Delete(root, recursive: true);
}

async Task FallbackDates()
{
    Assert(ArchivePlan.TryFilenameDate("20230817-Dokument.pdf", out var fromName) && fromName == new DateOnly(2023, 8, 17),
        "Scandatum am Anfang des Dateinamens wird erkannt");
    Assert(ArchivePlan.TryFilenameDate("2023-08-17_Scan.pdf", out fromName) && fromName == new DateOnly(2023, 8, 17),
        "ISO-Datum am Anfang des Dateinamens wird erkannt");
    Assert(!ArchivePlan.TryFilenameDate("20230230-Dokument.pdf", out _)
        && !ArchivePlan.TryFilenameDate("202308171-Dokument.pdf", out _)
        && !ArchivePlan.TryFilenameDate("Scan-20230817.pdf", out _), "Ungültige oder mehrdeutige Dateinamen werden nicht als Datum interpretiert");
    DateTime created = new(2026, 12, 5, 13, 49, 0);
    DateTime modified = new(2023, 12, 13, 14, 24, 0);
    DateOnly today = new(2027, 1, 1);
    var selected = ArchivePlan.SelectFallbackDate(created, "20230817-Dokument.pdf", modified, today);
    Assert(selected?.Date == new DateOnly(2026, 12, 5) && selected.Source == "file-modified",
        "Änderungsdatum hat Vorrang auch vor älterem Erstellungs- und Dateinamen-Datum");
    selected = ArchivePlan.SelectFallbackDate(DateTime.MinValue, "20230817-Dokument.pdf", modified, today);
    Assert(selected?.Date == new DateOnly(2023, 8, 17) && selected.Source == "filename",
        "Dateinamen-Datum folgt auf nicht verfügbares Änderungsdatum");
    selected = ArchivePlan.SelectFallbackDate(DateTime.MinValue, "scan.pdf", modified, today);
    Assert(selected?.Date == new DateOnly(2023, 12, 13) && selected.Source == "file-created",
        "Erstellungsdatum wird zuletzt verwendet");
    selected = ArchivePlan.SelectFallbackDate(new DateTime(2098, 1, 1), "20230817-Dokument.pdf", modified, today);
    Assert(selected?.Source == "filename" && selected.Date == new DateOnly(2023, 8, 17),
        "Zukünftiges Änderungsdatum wird zugunsten des Dateinamens übersprungen");
    selected = ArchivePlan.SelectFallbackDate(DateTime.FromFileTime(0), "20230817-Dokument.pdf", modified, today);
    Assert(selected?.Source == "filename", "Nicht verfügbarer Dateisystem-Zeitstempel wird übersprungen");
    Assert(ArchivePlan.SelectFallbackDate(new DateTime(2098, 1, 1), "20980101-scan.pdf", DateTime.MinValue, today) is null,
        "Zukünftige und nicht verfügbare Ersatzdaten werden nicht verwendet");

    string input = Path.Combine(root, "fallback-input");
    string output = Path.Combine(root, "fallback-output");
    Directory.CreateDirectory(input);
    string source = Path.Combine(input, "20230817-Dokument.pdf");
    await File.WriteAllTextAsync(source, "test");
    File.SetLastWriteTime(source, modified);
    var fallback = ArchivePlan.FindFallbackDate(source);
    Assert(fallback?.Date == new DateOnly(2023, 12, 13) && fallback.Source == "file-modified",
        "Änderungsdatum hat Vorrang vor Datum im Dateinamen");
    using var noDate = new FixedAnalyzer(null);
    var entry = await ArchivePlan.AnalyzeOneAsync(source, input, output, noDate, new HashSet<string>());
    Assert(entry.FileName == "20231213-Test.pdf" && entry.Date == "2023-12-13" && entry.DateSource == "file-modified",
        "Fehlendes Dokumentdatum wird durch gekennzeichnetes Änderungsdatum ergänzt");
    using var dated = new FixedAnalyzer("2020-01-02");
    entry = await ArchivePlan.AnalyzeOneAsync(source, input, output, dated, new HashSet<string>());
    Assert(entry.FileName == "20200102-Test.pdf" && entry.DateSource is null,
        "Belegtes Dokumentdatum hat Vorrang vor allen Ersatzquellen");
    string undated = Path.Combine(input, "scan.pdf");
    await File.WriteAllTextAsync(undated, "test");
    File.SetLastWriteTime(undated, modified);
    fallback = ArchivePlan.FindFallbackDate(undated);
    Assert(fallback?.Date == new DateOnly(2023, 12, 13) && fallback.Source == "file-modified",
        "Dateisystem-Änderungsdatum wird aus einer echten Datei übernommen");
}

async Task AnalysisHistoryTests()
{
    string? previous = Environment.GetEnvironmentVariable("ANALYSEDOCS_DATA_DIR");
    string data = Path.Combine(root, "history");
    Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", data);
    try
    {
        string input = Path.Combine(root, "history-input");
        string output = Path.Combine(root, "history-output");
        Directory.CreateDirectory(input);
        string file = Path.Combine(input, "scan.pdf");
        await File.WriteAllTextAsync(file, "original");
        string hash = await ArchivePlan.HashAsync(file);
        string oldPlan = Path.Combine(root, "old-plan.json");
        var entry = new PlanEntry(file, "Rechnungen", "20240101-Test.pdf", hash, null, "Test", 1, 1);
        await File.WriteAllTextAsync(oldPlan, JsonSerializer.Serialize(
            new PlanDocument(1, input, output, "test", [entry])));
        await Task.WhenAll(AnalysisHistory.RegisterPlanAsync(oldPlan), AnalysisHistory.RegisterPlanAsync(oldPlan));
        var history = await AnalysisHistory.LoadAsync();
        Assert(history.Find(file, hash) == oldPlan, "Registrierter Plan wird dauerhaft gefunden");
        Assert(history.Find(Path.Combine(input, "anderer-name.pdf"), hash) is null,
            "Gleiche Prüfsumme mit anderem Namen wird nicht übersprungen");
        Assert(history.Find(file, await ArchivePlan.HashAsync(oldPlan)) is null,
            "Gleicher Name mit anderer Prüfsumme wird nicht übersprungen");
        Assert((await AnalysisHistory.LoadAsync(oldPlan)).Find(file, hash) is null,
            "Aktueller Plan wird beim Vergleich mit früheren Plänen ausgeschlossen");
        string newPlan = Path.Combine(root, "skipped-plan.json");
        Assert(await ArchivePlan.CreateAsync(input, output, newPlan, "unbenutzt", 1, 10) == 0
            && !File.Exists(newPlan), "Bereits analysierte Datei wird ohne Modell und ohne leeren Plan übersprungen");

        string defaultPlans = Path.Combine(data, "plans");
        Directory.CreateDirectory(defaultPlans);
        string legacyPlan = Path.Combine(defaultPlans, "plan-legacy.json");
        File.Move(oldPlan, legacyPlan);
        history = await AnalysisHistory.LoadAsync();
        Assert(history.Find(file, hash) == legacyPlan, "Frühere automatisch gespeicherte Pläne werden erkannt");
        File.Delete(legacyPlan);
        Assert((await AnalysisHistory.LoadAsync()).Find(file, hash) is null,
            "Gelöschte Pläne führen nicht zum Verlust eines neuen Vorschlags");
    }
    finally { Environment.SetEnvironmentVariable("ANALYSEDOCS_DATA_DIR", previous); }
}

async Task ModelResponseRetries()
{
    const string valid = """{"date":"17.08.23","title":"Quittung","category":"Quittungen","reason":"Beleg","taxSuggested":false,"taxReason":null}""";
    int calls = 0;
    var analysis = await DocumentAnalyzer.RequestAnalysisAsync((attempt, context, _) =>
    {
        Assert(attempt == calls++, "Wiederholungsnummer");
        Assert(context == 8192, "Ungültiges JSON ohne Kontextlimit erhöht das Kontextfenster nicht");
        return Task.FromResult(new DocumentAnalyzer.ModelResponse(attempt == 0 ? "{" : valid));
    }, CancellationToken.None);
    Assert(calls == 2 && analysis.Title == "Quittung", "Unvollständiges JSON wird erneut angefordert");

    calls = 0;
    analysis = await DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
        Task.FromResult(new DocumentAnalyzer.ModelResponse(calls++ == 0 ? """{"title":"","category":"Quittungen","reason":"Beleg"}""" : valid)),
        CancellationToken.None);
    Assert(calls == 2 && analysis.Title == "Quittung", "Inhaltlich ungültige Modellantwort wird erneut angefordert");

    calls = 0;
    await ExpectFailure(() => DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
    {
        calls++;
        return Task.FromResult(new DocumentAnalyzer.ModelResponse("""{"title":"Test","category":"Quittungen","reason":"Beleg"}"""));
    }, CancellationToken.None), "Steuerrelevanz");
    Assert(calls == 3, "Fehlende Steuereinschätzung führt zu einer expliziten Fehlermeldung statt stillschweigend zu nein");

    calls = 0;
    await ExpectFailure(() => DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
    {
        calls++;
        return Task.FromResult(new DocumentAnalyzer.ModelResponse("{"));
    }, CancellationToken.None), "nach 3 Versuchen");
    Assert(calls == 3, "Ungültiges JSON wird nur begrenzt wiederholt");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    calls = 0;
    try
    {
        await DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
        {
            calls++;
            return Task.FromResult(new DocumentAnalyzer.ModelResponse(valid));
        }, cancelled.Token);
        throw new Exception("Abbruch wurde nicht beachtet.");
    }
    catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
    Assert(calls == 0, "Abbruch verhindert weitere Modellanfragen");

    calls = 0;
    await ExpectFailure(() => DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
    {
        calls++;
        throw new HttpRequestException("Ollama nicht erreichbar");
    }, CancellationToken.None), "nicht erreichbar");
    Assert(calls == 1, "Verbindungsfehler werden nicht als ungültiges JSON wiederholt");

    var sizes = new List<int>();
    analysis = await DocumentAnalyzer.RequestAnalysisAsync((attempt, context, _) =>
    {
        sizes.Add(context);
        return Task.FromResult(attempt == 0
            ? new DocumentAnalyzer.ModelResponse("{", "length", 8191)
            : new DocumentAnalyzer.ModelResponse(valid, "stop", 9000));
    }, CancellationToken.None);
    Assert(sizes.SequenceEqual(new[] { 8192, 16384 }) && analysis.Title == "Quittung",
        "Bei abgeschnittener Antwort wird das Kontextfenster vergrößert");

    sizes.Clear();
    analysis = await DocumentAnalyzer.RequestAnalysisAsync((attempt, context, _) =>
    {
        sizes.Add(context);
        return Task.FromResult(attempt == 0
            ? new DocumentAnalyzer.ModelResponse(valid, "stop", 7500)
            : new DocumentAnalyzer.ModelResponse(valid, "stop", 7500));
    }, CancellationToken.None);
    Assert(sizes.SequenceEqual(new[] { 8192, 16384 }),
        "Auch gültiges JSON wird bei fast vollem Kontext sicherheitshalber wiederholt");

    sizes.Clear();
    await ExpectFailure(() => DocumentAnalyzer.RequestAnalysisAsync((_, context, _) =>
    {
        sizes.Add(context);
        return Task.FromResult(new DocumentAnalyzer.ModelResponse(valid, "length", context - 1));
    }, CancellationToken.None), "32768 Token");
    Assert(sizes.SequenceEqual(new[] { 8192, 16384, 32768 }),
        "Auch gültig aussehende abgeschnittene Antworten werden nach begrenzten Versuchen abgelehnt");
}

async Task CategorySuggestions()
{
    const string proposal = """{"date":null,"title":"Bescheid","category":"Sonstiges","categorySuggestion":"Vereine","reason":"Mitgliedschaft","taxSuggested":true,"taxReason":"Beleg"}""";
    Analysis result = await DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
        Task.FromResult(new DocumentAnalyzer.ModelResponse(proposal)), CancellationToken.None);
    Assert(result.Category == "Sonstiges" && result.CategorySuggestion == "Vereine"
        && result.TaxSuggested == true && result.TaxReason == "Beleg",
        "Kategorie- und Steuervorschlag werden getrennt von bestätigten Entscheidungen übernommen");
    result = await DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
        Task.FromResult(new DocumentAnalyzer.ModelResponse(proposal.Replace("Vereine", "../Vereine"))), CancellationToken.None);
    Assert(result.CategorySuggestion is null && result.Reason.Contains("Warnung"),
        "Unsicherer KI-Vorschlag wird mit Warnung verworfen");
    string dynamicAnswer = proposal.Replace("Sonstiges", "Vereine").Replace("\"Vereine\",\"reason\"", "null,\"reason\"");
    result = await DocumentAnalyzer.RequestAnalysisAsync((_, _, _) =>
        Task.FromResult(new DocumentAnalyzer.ModelResponse(dynamicAnswer)), CancellationToken.None,
        ["Sonstiges", "Vereine"]);
    Assert(result.Category == "Vereine" && result.CategorySuggestion is null,
        "Dynamische Kategorie wird von der Modellvalidierung akzeptiert");
    Assert(DocumentAnalyzer.ApplyFolderFallback(new Analysis(null, "Mitteilung", "Sonstiges", "Test"),
        "Vereine", ["Sonstiges", "Vereine"]).Category == "Vereine",
        "Dynamische Kategorien gelten auch für den Ordnerrückfall");
    var fixture = await Fixture("suggestion");
    using var analyzer = new FixedAnalyzer("2024-01-01", "Vereine", true);
    PlanEntry entry = await ArchivePlan.AnalyzeOneAsync(fixture.Source, fixture.Input, fixture.Output, analyzer, new HashSet<string>());
    Assert(entry.Category == "Rechnungen" && entry.CategorySuggestion == "Vereine"
        && entry.TaxSuggested == true && entry.TaxConfirmed is null,
        "Vorschläge werden im Plan gespeichert, aber nicht als Ziel oder Bestätigung verwendet");
    foreach (string invalid in new[] { "../escape", @"foo\bar", "CON", "foo." })
    {
        var unsafeFixture = await Fixture("unsafe-" + Guid.NewGuid().ToString("N"), invalid);
        await ExpectFailure(() => ArchivePlan.ApplyAsync(unsafeFixture.Plan, false), "ungültigen Eintrag");
        Assert(!Directory.Exists(unsafeFixture.Output), "Unsichere Kategorie darf kein Archiv erzeugen");
    }
}

async Task SmbArchive(string smbRoot)
{
    string folder = "analysedocs-test-" + Guid.NewGuid().ToString("N");
    string smbOutput = SmbPaths.Child(smbRoot, folder);
    string localOutput = SmbPaths.Resolve(smbOutput);
    if (Directory.Exists(localOutput) || File.Exists(localOutput))
        throw new IOException("Das temporäre SMB-Testverzeichnis existiert bereits.");
    Directory.CreateDirectory(localOutput);
    try
    {
        foreach (bool move in new[] { false, true })
        {
            var fixture = await Fixture(move ? "smb-move" : "smb-copy");
            var plan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(fixture.Plan))!;
            string output = SmbPaths.Child(smbOutput, move ? "move" : "copy");
            plan = plan with { Output = output };
            plan.Entries[0] = plan.Entries[0] with { TaxConfirmed = true, TaxYear = 2025 };
            await ArchivePlan.ApplyAsync(plan, move);
            Assert(await File.ReadAllTextAsync(Path.Combine(localOutput, move ? "move" : "copy", "Rechnungen", "20240101-Test.pdf")) == "original"
                && await File.ReadAllTextAsync(Path.Combine(localOutput, move ? "move" : "copy", "Steuererklärung", "2025", "20240101-Test.pdf")) == "original"
                && File.Exists(fixture.Source) == !move,
                "SMB-Archivierung und Steuerkopie erhalten den Inhalt beim Kopieren und Verschieben");
        }
        foreach (bool move in new[] { false, true })
        {
            string input = SmbPaths.Child(smbOutput, move ? "remote-input-move" : "remote-input-copy");
            string localInput = SmbPaths.Resolve(input);
            Directory.CreateDirectory(localInput);
            string source = Path.Combine(localInput, "synthetic.pdf");
            await File.WriteAllTextAsync(source, "synthetic remote source");
            var entry = new PlanEntry(SmbPaths.Child(input, "synthetic.pdf"), "Bank", "20240101-Remote.pdf",
                await ArchivePlan.HashAsync(source), "2024-01-01", "Test", 1, 1);
            string output = SmbPaths.Child(smbOutput, move ? "remote-output-move" : "remote-output-copy");
            await ArchivePlan.ApplyAsync(new PlanDocument(1, input, output, "test", [entry]), move);
            Assert(await File.ReadAllTextAsync(Path.Combine(SmbPaths.Resolve(output), "Bank", entry.FileName)) == "synthetic remote source"
                && File.Exists(source) == !move, "SMB-Quelle kann sicher kopiert und verschoben werden");
        }
        var collisionFixture = await Fixture("smb-collision");
        var collisionPlan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(collisionFixture.Plan))!;
        string collisionOutput = SmbPaths.Child(smbOutput, "collisions");
        string collisionDirectory = Path.Combine(SmbPaths.Resolve(collisionOutput), "Rechnungen");
        Directory.CreateDirectory(collisionDirectory);
        string collisionTarget = Path.Combine(collisionDirectory, collisionPlan.Entries[0].FileName);
        await File.WriteAllTextAsync(collisionTarget, "existing");
        string second = Path.Combine(collisionFixture.Input, "second.pdf");
        await File.WriteAllTextAsync(second, "second");
        collisionPlan.Entries.Add(new PlanEntry(second, "Rechnungen", "20240101-Second.pdf",
            await ArchivePlan.HashAsync(second), null, "Test", 1, 1));
        var results = new List<ArchiveExecutionEntry>();
        await ArchivePlan.ApplyAsync(collisionPlan with { Output = collisionOutput }, false,
            onResult: result => { results.Add(result); return Task.CompletedTask; });
        Assert(results.Select(result => result.Status).SequenceEqual(new[] { "skipped", "success" })
            && await File.ReadAllTextAsync(collisionTarget) == "existing"
            && await File.ReadAllTextAsync(Path.Combine(collisionDirectory, "20240101-Second.pdf")) == "second",
            "SMB-Zielkonflikt wird übersprungen und das nächste Dokument archiviert");
    }
    finally { Directory.Delete(localOutput, recursive: true); }
}

async Task TaxArchive()
{
    foreach (bool move in new[] { false, true })
    {
        var fixture = await Fixture(move ? "tax-move" : "tax-copy");
        var plan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(fixture.Plan))!;
        plan.Entries[0] = plan.Entries[0] with { TaxSuggested = true, TaxReason = "Nachweis", TaxConfirmed = true, TaxYear = 2025 };
        await ArchivePlan.ApplyAsync(plan, move);
        Assert(await File.ReadAllTextAsync(Path.Combine(fixture.Output, "Rechnungen", "20240101-Test.pdf")) == "original"
            && await File.ReadAllTextAsync(Path.Combine(fixture.Output, "Steuererklärung", "2025", "20240101-Test.pdf")) == "original"
            && File.Exists(fixture.Source) == !move,
            "Bestätigte Steuerkopie und reguläres Ziel funktionieren beim Kopieren und Verschieben");
    }

    var pending = await Fixture("tax-pending");
    var pendingPlan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(pending.Plan))!;
    pendingPlan.Entries[0] = pendingPlan.Entries[0] with { TaxSuggested = true, TaxReason = "Nachweis" };
    await ArchivePlan.ApplyAsync(pendingPlan, false);
    Assert(!Directory.Exists(Path.Combine(pending.Output, "Steuererklärung")),
        "Unbestätigter KI-Vorschlag erzeugt keine Steuerkopie");

    var collision = await Fixture("tax-collision");
    var collisionPlan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(collision.Plan))!;
    collisionPlan.Entries[0] = collisionPlan.Entries[0] with { TaxConfirmed = true, TaxYear = 2025 };
    string taxDirectory = Path.Combine(collision.Output, "Steuererklärung", "2025");
    Directory.CreateDirectory(taxDirectory);
    await File.WriteAllTextAsync(Path.Combine(taxDirectory, "20240101-Test.pdf"), "existing");
    await ExpectFailure(() => ArchivePlan.ApplyAsync(collisionPlan, true), "existiert bereits");
    Assert(File.Exists(collision.Source) && !Directory.Exists(Path.Combine(collision.Output, "Rechnungen"))
        && await File.ReadAllTextAsync(Path.Combine(taxDirectory, "20240101-Test.pdf")) == "existing",
        "Steuerziel-Kollision wird vor allen Dateioperationen abgelehnt");
    collisionPlan.Entries[0] = collisionPlan.Entries[0] with { TaxYear = null };
    await ExpectFailure(() => ArchivePlan.ApplyAsync(collisionPlan, false), "Steuerjahr");

    var duplicate = await Fixture("tax-duplicate");
    var duplicatePlan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(duplicate.Plan))!;
    string second = Path.Combine(duplicate.Input, "second.pdf");
    await File.WriteAllTextAsync(second, "second");
    duplicatePlan.Entries[0] = duplicatePlan.Entries[0] with { TaxConfirmed = true, TaxYear = 2025 };
    duplicatePlan.Entries.Add(duplicatePlan.Entries[0] with { Source = second, Category = "Bank", Sha256 = await ArchivePlan.HashAsync(second) });
    await ExpectFailure(() => ArchivePlan.ApplyAsync(duplicatePlan, false), "Doppeltes Steuerziel");
    Assert(!Directory.Exists(duplicate.Output), "Doppelte Steuerziele verhindern die gesamte Ausführung");
    if (!OperatingSystem.IsWindows())
    {
        var link = await Fixture("tax-symlink");
        var linkPlan = JsonSerializer.Deserialize<PlanDocument>(await File.ReadAllTextAsync(link.Plan))!;
        linkPlan.Entries[0] = linkPlan.Entries[0] with { TaxConfirmed = true, TaxYear = 2025 };
        Directory.CreateDirectory(link.Output);
        string outside = Path.Combine(root, "tax-external");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(link.Output, "Steuererklärung"), outside);
        await ExpectFailure(() => ArchivePlan.ApplyAsync(linkPlan, false), "Symbolischer Link");
        Assert(!Directory.EnumerateFiles(outside).Any() && File.Exists(link.Source),
            "Steuerkopie folgt keinen symbolischen Links");
    }
}

async Task<(string Input, string Output, string Source, string Plan)> Fixture(string name, string category = "Rechnungen")
{
    string folder = Path.Combine(root, name);
    string input = Path.Combine(folder, "input");
    string output = Path.Combine(folder, "output");
    Directory.CreateDirectory(input);
    string source = Path.Combine(input, "original.pdf");
    await File.WriteAllTextAsync(source, "original");
    string hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source)));
    var entry = new PlanEntry(source, category, "20240101-Test.pdf", hash, "2024-01-01", "Test", 1, 1);
    string plan = Path.Combine(folder, "plan.json");
    await File.WriteAllTextAsync(plan, JsonSerializer.Serialize(new PlanDocument(1, input, output, "test", [entry])));
    return (input, output, source, plan);
}

async Task CopyAndCollision()
{
    var fixture = await Fixture("copy");
    await ArchivePlan.ApplyAsync(fixture.Plan, false);
    string target = Path.Combine(fixture.Output, "Rechnungen", "20240101-Test.pdf");
    Assert(File.Exists(fixture.Source) && await File.ReadAllTextAsync(target) == "original", "Kopie und Original");
    await ExpectFailure(() => ArchivePlan.ApplyAsync(fixture.Plan, false), "existiert bereits");
    Assert(await File.ReadAllTextAsync(target) == "original", "Kollision überschreibt nichts");
    bool refused = false;
    try { await ArchivePlan.CopyStreamAsync(fixture.Source, target); }
    catch (IOException) { refused = true; }
    Assert(refused && await File.ReadAllTextAsync(target) == "original",
        "Streamkopie überschreibt und entfernt keine bereits vorhandene Datei");
}

async Task ChangedSource()
{
    var fixture = await Fixture("changed");
    await File.WriteAllTextAsync(fixture.Source, "geändert");
    await ExpectFailure(() => ArchivePlan.ApplyAsync(fixture.Plan, false), "verändert");
    Assert(!Directory.Exists(fixture.Output), "Geänderte Quelle erzeugt kein Archiv");
}

async Task Move()
{
    var fixture = await Fixture("move");
    await ArchivePlan.ApplyAsync(fixture.Plan, true);
    Assert(!File.Exists(fixture.Source) && File.Exists(Path.Combine(fixture.Output, "Rechnungen", "20240101-Test.pdf")),
        "Verschieben statt Kopieren");
}

async Task EscapingPath()
{
    var fixture = await Fixture("escape");
    string json = await File.ReadAllTextAsync(fixture.Plan);
    await File.WriteAllTextAsync(fixture.Plan, json.Replace("20240101-Test.pdf", "../escape.pdf"));
    await ExpectFailure(() => ArchivePlan.ApplyAsync(fixture.Plan, false), "ungültigen Eintrag");
    Assert(!Directory.Exists(fixture.Output), "Manipulierter Zielpfad wird abgelehnt");
}

async Task NewCategories()
{
    foreach (string category in new[] { "Arbeit und Gehalt", "Finanzen und Steuern", "Post und Zugangsdaten" })
    {
        var fixture = await Fixture(category, category);
        await ArchivePlan.ApplyAsync(fixture.Plan, false);
        Assert(File.Exists(Path.Combine(fixture.Output, category, "20240101-Test.pdf")), $"Kategorie {category}");
    }
}

async Task SymlinkDestination()
{
    var fixture = await Fixture("symlink");
    Directory.CreateDirectory(fixture.Output);
    string external = Path.Combine(root, "external");
    Directory.CreateDirectory(external);
    Directory.CreateSymbolicLink(Path.Combine(fixture.Output, "Rechnungen"), external);
    await ExpectFailure(() => ArchivePlan.ApplyAsync(fixture.Plan, false), "Symbolischer Link");
    Assert(Directory.GetFiles(external).Length == 0, "Symbolischer Link wird nicht beschrieben");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception($"Test fehlgeschlagen: {message}");
}

static async Task ExpectFailure(Func<Task> action, string message)
{
    try { await action(); }
    catch (Exception ex) when (ex.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new Exception($"Erwarteter Fehler blieb aus: {message}");
}

sealed class FixedAnalyzer(string? date, string? suggestion = null, bool? taxSuggested = null) : IDocumentAnalyzer
{
    public Task CheckModelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<Analysis> AnalyzeAsync(string file, string? sourceFolder, CancellationToken cancellationToken = default)
        => Task.FromResult(new Analysis(date, "Test", "Rechnungen", "Test", 1, 1, suggestion, taxSuggested,
            taxSuggested == true ? "Nachweis" : null));
    public void Dispose() { }
}
