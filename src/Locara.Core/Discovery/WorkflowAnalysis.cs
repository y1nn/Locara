namespace Locara.Core;

/// <summary>Local evidence from an existing scan. No files are reopened and no model is called.</summary>
public sealed record WorkflowAnalysis(string Engine, string[] Formats, string[] Locales,
    int Mixed, int Diagnostics, int Duplicates, int Protected, string[] RepeatedTerms)
{
    public bool SpecificEngine => Engine is not ("" or "generic" or "auto");

    public static WorkflowAnalysis Read(ProjectStore project, IReadOnlyList<FileQualitySummary> files)
    {
        var settings = new ProjectSettings(project);
        string engine = settings.ScannedEngine;
        int duplicates = 0, protectedLines = 0;
        var terms = new List<string>();
        // SQLite groups repeated lines so token parsing runs once per unique source.
        project.Query("""
            SELECT source, COUNT(*) AS uses FROM units WHERE active=1
            GROUP BY source ORDER BY uses DESC, source
            """, row =>
        {
            string source = row.GetString(0);
            int count = row.GetInt32(1);
            duplicates += count - 1;
            if (Tokens.Find(source, engine).Count != 0) protectedLines += count;
            if (terms.Count < 3 && count > 1 && source.Length is >= 3 and <= 48 && source.Any(char.IsLetter))
                terms.Add(source);
            return 0;
        });
        return new(engine,
            files.Select(f => f.Format).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray(),
            files.Select(f => LocaleClassifier.ExtractPathLocale(f.Path)).OfType<string>()
                .Where(code => code.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray(),
            files.Count(f => f.Verdict == FileQualityVerdict.Mixed), settings.ReadScanErrors().Count,
            duplicates, protectedLines, terms.ToArray());
    }
}
