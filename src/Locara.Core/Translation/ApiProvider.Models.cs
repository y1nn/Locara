namespace Locara.Core;

public sealed partial class ApiProvider
{
    public static async Task<IReadOnlyList<string>> ListModels(ProviderOptions options, CancellationToken cancellation)
    {
        var adapter = AiProviderAdapters.Resolve(options.Provider);
        if (!adapter.SupportsModelListing) return [];

        string endpoint = ResolveBaseAddress(options).AbsoluteUri.TrimEnd('/') + "/models";
        var models = new SortedSet<string>(StringComparer.Ordinal);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            string url = cursor == null ? endpoint : $"{endpoint}?{adapter.ModelsQueryParameter}={Uri.EscapeDataString(cursor)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var json = await SendRequest(request, options, cancellation, inspectPrivateCertificate: true);
            cursor = adapter.ParseModelsPage(json.RootElement, models);
            if (cursor != null && (cursor.Length > 2048 || cursor.Any(char.IsControl) || !seenCursors.Add(cursor) || seenCursors.Count > 50))
                throw new InvalidDataException("تعذّر إكمال صفحات قائمة النماذج.");
        } while (!string.IsNullOrEmpty(cursor));

        return models.ToArray();
    }
}
