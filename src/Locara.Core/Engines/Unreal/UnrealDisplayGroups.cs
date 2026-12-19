using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locara.Core;

public enum UnrealDisplayMode
{
    Inherit = 0,
    Logical = 1,
    Shape = 2,
    AnchorLeft = 3
}

internal sealed class UnrealDisplayGroups
{
    private readonly FrozenDictionary<string, UnrealDisplayMode> modes;
    internal string Digest { get; }

    internal UnrealDisplayGroups(Dictionary<string, UnrealDisplayMode> entries)
    {
        modes = entries.ToFrozenDictionary(StringComparer.Ordinal);
        Digest = Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(
            entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)));
    }

    internal int Count => modes.Count;

    internal UnrealDisplayMode ModeFor(string unitId) => modes.GetValueOrDefault(unitId);

    internal object AddMetadata(object properties)
    {
        var metadata = JsonSerializer.SerializeToNode(properties)!.AsObject();
        metadata["unrealArabicOverrides"] = new JsonObject { ["count"] = Count, ["digest"] = Digest };
        return metadata;
    }

    internal static Dictionary<string, UnrealDisplayMode> Read(string serialized)
    {
        if (serialized.Length == 0) return new(StringComparer.Ordinal);

        try
        {
            var entries = JsonSerializer.Deserialize<Dictionary<string, UnrealDisplayMode>>(serialized);
            return entries?.Where(entry => entry.Key.Length > 0 && entry.Value is
                    UnrealDisplayMode.Logical or UnrealDisplayMode.Shape or UnrealDisplayMode.AnchorLeft)
                .ToDictionary(StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }
}
