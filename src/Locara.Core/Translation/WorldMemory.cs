using System.Text.Json;
using System.Text.Json.Serialization;

namespace Locara.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WorldFactKind>))]
public enum WorldFactKind { Speaker, Relationship, Style, Location, Terminology, PriorEvent }

public sealed record WorldFact(WorldFactKind Kind, string Match, string Note);

/// <summary>Curated reference notes for one source. Reading a project never enables sharing by default.</summary>
public sealed record WorldMemory(string Scope, bool IncludeInRequests, WorldFact[] Facts)
{
    public const int Limit = 300;
    private static string Key(string scope) => "world_memory_v1:" + scope;

    public static WorldMemory Load(ProjectStore store, string scope)
    {
        if (scope.Length == 0 || scope != store.Get("source_scope")) throw new InvalidOperationException();
        var raw = store.Get(Key(scope));
        if (raw.Length == 0) return new(scope, false, []);
        if (raw.Length > 1_500_000) throw new InvalidDataException();
        var memory = JsonSerializer.Deserialize<WorldMemory>(raw) ?? throw new InvalidDataException();
        if (memory.Scope != scope || !memory.Valid()) throw new InvalidDataException();
        return memory;
    }

    private bool Valid() => Facts is { Length: <= Limit } && Facts.All(f => f != null && Enum.IsDefined(f.Kind)
        && !string.IsNullOrWhiteSpace(f.Match) && f.Match.Length <= 120 && !f.Match.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(f.Note) && f.Note.Length <= 480 && !f.Note.Contains('\0'));

    public bool TrySave(ProjectStore store, WorldMemory original)
    {
        if (!Valid() || original.Scope != Scope) throw new ArgumentException();
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            var current = Load(store, Scope);
            if (current.IncludeInRequests != original.IncludeInRequests || !current.Facts.SequenceEqual(original.Facts))
            {
                store.Execute("ROLLBACK");
                return false;
            }
            store.Set(Key(Scope), JsonSerializer.Serialize(this));
            store.Execute("COMMIT");
            return true;
        }
        catch { store.Execute("ROLLBACK"); throw; }
    }

    internal WorldFact[]? Relevant(TeamRow[] rows, int bytes, JsonSerializerOptions json)
    {
        if (!IncludeInRequests || Facts.Length == 0 || bytes <= 2) return null;
        string sources = string.Join('\n', rows.Select(r => r.Source));
        string labels = string.Join('\n', rows.Select(r => r.Context.Replace('_', ' ') +
            (GameTermMiner.TryExtractSpeaker("", r.Locator, out var speaker) ? "\n" + speaker : "")));
        var matches = Facts.Distinct().Select(f => (Fact: f,
            Score: LiveGlossary.ContainsWholeTerm(sources, f.Match, false) ? 2 :
                LiveGlossary.ContainsWholeTerm(labels, f.Match, false) ? 1 : 0))
            .Where(item => item.Score > 0).OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Fact.Match.Length);
        var selected = new List<WorldFact>();
        bytes -= 2;
        foreach (var (fact, _) in matches)
        {
            int cost = JsonSerializer.SerializeToUtf8Bytes(fact, json).Length + (selected.Count > 0 ? 1 : 0);
            if (cost > bytes) continue;
            selected.Add(fact);
            bytes -= cost;
            if (selected.Count == 12) break;
        }
        return selected.Count == 0 ? null : selected.ToArray();
    }
}
