using System.Text.RegularExpressions;

namespace AnalyseDocs.Web;

internal sealed record CorrectionRule(string SuggestedCategory, string SuggestedTitle, string TargetCategory, string TargetTitle);

internal sealed class LearningStore
{
    private string RulePath => Path.Combine(LocalStorage.DataDirectory, "rules.json");

    public async Task<List<CorrectionRule>> LoadAsync()
    {
        if (!File.Exists(RulePath)) return [];
        var rules = await LocalStorage.ReadAsync<List<CorrectionRule>>(RulePath);
        if (rules.Any(r => r is null || !CategoryStore.IsSafeName(r.SuggestedCategory)
            || !CategoryStore.IsSafeName(r.TargetCategory)
            || string.IsNullOrWhiteSpace(r.SuggestedTitle) || string.IsNullOrWhiteSpace(r.TargetTitle)))
            throw new InvalidOperationException("Die gespeicherten Zuordnungsregeln sind ungültig.");
        return rules;
    }

    public async Task RememberAsync(PlanEntry original, string category, string fileName)
    {
        ValidateRule(original, category, fileName);
        string sourceCategory = original.SuggestedCategory ?? original.Category;
        string suggestedName = original.SuggestedFileName ?? original.FileName;
        string suggestedTitle = TitlePart(suggestedName);
        string targetTitle = TitlePart(fileName);
        if (ArchivePlan.SafeTitle(targetTitle) != targetTitle)
            throw new ArgumentException("Für eine Regel darf der Titel nur Buchstaben, Zahlen, Bindestriche und Unterstriche enthalten.");
        var rules = await LoadAsync();
        rules.RemoveAll(rule => Matches(rule, sourceCategory, suggestedTitle));
        rules.Add(new CorrectionRule(sourceCategory, suggestedTitle, category, targetTitle));
        await LocalStorage.WriteAsync(RulePath, rules);
    }

    public async Task DeleteAsync(string suggestedCategory, string suggestedTitle)
    {
        var rules = await LoadAsync();
        int removed = rules.RemoveAll(rule => Matches(rule, suggestedCategory, suggestedTitle));
        if (removed == 0) throw new InvalidOperationException("Die Regel wurde nicht gefunden.");
        await LocalStorage.WriteAsync(RulePath, rules);
    }

    public static void ValidateRule(PlanEntry original, string category, string fileName)
    {
        if (!CategoryStore.IsSafeName(category))
            throw new ArgumentException("Ungültige Zielkategorie für die Regel.");
        string sourceCategory = original.SuggestedCategory ?? original.Category;
        if (!CategoryStore.IsSafeName(sourceCategory))
            throw new ArgumentException("Ungültige ursprüngliche Kategorie für die Regel.");
        _ = TitlePart(original.SuggestedFileName ?? original.FileName);
        string targetTitle = TitlePart(fileName);
        if (ArchivePlan.SafeTitle(targetTitle) != targetTitle)
            throw new ArgumentException("Für eine Regel darf der Titel nur Buchstaben, Zahlen, Bindestriche und Unterstriche enthalten.");
    }

    public static Analysis Apply(Analysis analysis, IReadOnlyList<CorrectionRule> rules, IReadOnlyList<string>? categories = null)
    {
        string title = ArchivePlan.SafeTitle(analysis.Title);
        CorrectionRule? rule = rules.LastOrDefault(r => Matches(r, analysis.Category, title));
        if (rule is not null && categories is not null && !categories.Contains(rule.TargetCategory, StringComparer.Ordinal))
            return analysis with { Reason = analysis.Reason + " Eine gespeicherte Regel verweist auf eine nicht mehr verfügbare Kategorie; bitte prüfen." };
        return rule is null ? analysis : analysis with
        {
            Category = rule.TargetCategory,
            Title = rule.TargetTitle,
            Reason = analysis.Reason + " Eine gespeicherte Zuordnungsregel wurde angewendet; bitte prüfen."
        };
    }

    private static bool Matches(CorrectionRule rule, string category, string title) =>
        string.Equals(rule.SuggestedCategory, category, StringComparison.OrdinalIgnoreCase)
        && string.Equals(rule.SuggestedTitle, title, StringComparison.OrdinalIgnoreCase);

    private static string TitlePart(string name)
    {
        Match match = Regex.Match(name, @"^(?:\d{8}|Ohne-Datum)-(.+)\.(?:pdf|docx?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) throw new ArgumentException("Eine Regel benötigt einen Dateinamen mit Datumspräfix oder Ohne-Datum.");
        return match.Groups[1].Value;
    }
}
