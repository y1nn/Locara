namespace Locara.Core;

internal readonly record struct BridgeSelection(string Source, string Package, string Scan, ContentCategory Categories)
{
    internal static BridgeSelection Read(ProjectStore store)
    {
        var settings = new ProjectSettings(store);
        return new(settings.SourceScope, settings.ScannedPackage, settings.ScanVersion, settings.SelectedContentCategories);
    }
}

/// <summary>One dialog's work queue. A filter change or refresh re-reads the scope,
/// while normal advances fetch only the next page, in the original numeric order.</summary>
public sealed class ChatBridgeSession(IReadOnlyList<Unit>? explicitScope = null)
{
    private readonly Dictionary<ChatBridgeUnitFilter, HashSet<string>> completed = [];
    private readonly LinkedList<string> remaining = [];
    private readonly List<ContextLine> context = [];
    private readonly Dictionary<string, LinkedListNode<string>> pageNodes = new(StringComparer.Ordinal);
    private BridgeSelection? selection;
    private ChatBridgeUnitFilter activeFilter;
    private bool reload;

    public ChatBridgeScopeCounts Counts { get; private set; } = new(0, 0, 0, 0);
    public int RemainingCount => remaining.Count;

    public ChatBridgeBatch Next(ProjectStore store, ChatBridgeUnitFilter filter, int size, bool refresh = false)
    {
        var key = BridgeSelection.Read(store);
        if (selection != key)
        {
            completed.Clear();
            context.Clear();
            reload = true;
        }

        if (reload || refresh || activeFilter != filter)
        {
            var rows = ChatBridge.ResolveScope(store, explicitScope);
            Counts = ChatBridge.Count(rows);
            if (activeFilter != filter) context.Clear();
            activeFilter = filter;
            if (!completed.TryGetValue(filter, out var saved))
                completed[filter] = saved = new(StringComparer.Ordinal);
            remaining.Clear();
            foreach (var row in ChatBridge.Order(rows.Where(r => ChatBridge.Matches(r, filter) && !saved.Contains(r.Id))))
                remaining.AddLast(row.Id);
            selection = key;
            reload = false;
        }

        size = Math.Clamp(size, 1, 200);
        pageNodes.Clear();
        var ids = new List<string>(size);
        for (var node = remaining.First; node != null && ids.Count < size; node = node.Next)
        {
            ids.Add(node.Value);
            pageNodes.Add(node.Value, node);
        }
        var page = store.UnitsByExactIds(ids);
        if (ids.Count != page.Count || page.Any(row => !ChatBridge.Matches(row, filter)))
        {
            // A concurrent edit changed eligibility. Retry only once.
            if (refresh) throw new InvalidOperationException("تغيّر نطاق النصوص أثناء التحميل، حدّث الدفعة.");
            return Next(store, filter, size, refresh: true);
        }
        return ChatBridge.PrepareBatch(store, page, remaining.Count, size, context, filter);
    }

    public ChatBridgeApplyResult Apply(ProjectStore store, ChatBridgeParseResult reply, bool autoApprove = false)
    {
        if (selection == null) throw new InvalidOperationException("حمّل الدفعة أولاً.");
        if (reply.Items.Any(item => !pageNodes.ContainsKey(item.Unit.Id)))
            return new ChatBridgeApplyResult(0, 0, reply.Items.Count, 0, []);
        var result = ChatBridge.Apply(store, reply, autoApprove, skipTokenErrors: true, pendingOnly: activeFilter == ChatBridgeUnitFilter.PendingOnly,
            expectedSelection: selection);
        if (result.SkippedStaleCount > 0) reload = true;
        if (result.AppliedCount == 0) return result;

        var saved = completed[activeFilter];
        foreach (var item in result.SavedItems)
        {
            saved.Add(item.Unit.Id);
            remaining.Remove(pageNodes[item.Unit.Id]);
            pageNodes.Remove(item.Unit.Id);
            GameTermMiner.TryExtractSpeaker(item.Unit.Source, item.Unit.Context, out string speaker);
            context.Add(new(item.Unit.Source, item.Target, string.IsNullOrWhiteSpace(speaker) ? null : speaker));
            Counts = Counts with
            {
                Pending = Counts.Pending - (item.Unit.Status == "pending" ? 1 : 0),
                Drafts = Counts.Drafts - (item.Unit.Status is "translated" or "imported" ? 1 : 0) + (autoApprove ? 0 : 1),
                Approved = Counts.Approved - (item.Unit.Status == "approved" ? 1 : 0) + (autoApprove ? 1 : 0)
            };
        }
        if (context.Count > 6) context.RemoveRange(0, context.Count - 6);
        return result;
    }

    public void RecordPackImport(ChatBridgeUnitFilter filter, ChatBridgeApplyResult result)
    {
        if (!completed.TryGetValue(filter, out var saved))
            completed[filter] = saved = new(StringComparer.Ordinal);
        saved.UnionWith(result.SavedItems.Select(i => i.Unit.Id));
        reload = true;
    }

    public AgentPackExportResult ExportRemaining(ProjectStore store, string directory, int size)
    {
        if (selection != BridgeSelection.Read(store) || reload)
            throw new InvalidOperationException("تغيّر نطاق الترجمة، حدّث الدفعة قبل التصدير.");
        var rows = store.UnitsByExactIds(remaining.ToArray());
        if (rows.Count != remaining.Count || rows.Any(row => !ChatBridge.Matches(row, activeFilter)))
            throw new InvalidOperationException("تغيّرت حالة بعض السطور، حدّث الدفعة قبل التصدير.");
        return ChatBridge.ExportOrdered(store, directory, size, rows, activeFilter);
    }
}
