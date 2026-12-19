namespace Locara.Core;

/// <summary>One read of the installation and the build choices shown alongside it.</summary>
public sealed record InstallationOverview(
    string Destination, InPlaceInstallInspection Inspection, string Engine,
    bool HasActivePot, List<string> SiblingPos, string SavedPoTarget,
    IReadOnlyList<TargetLanguageSlot> LanguageSlots, string SavedLanguageSlot,
    UnityRtlPluginInspection? RtlPlugin, bool IncludeRtlPlugin, bool GameMakerShape, string? Warning,
    UnrealArabicDisplayOptions? UnrealDisplay = null, IReadOnlyList<string>? OrphanedLocaraPatches = null)
{
    public static InstallationOverview Read(ProjectStore project, string? password = null, CancellationToken cancellation = default)
    {
        var inspection = PackageInstaller.InspectInPlaceStatus(project, cancellation);
        var settings = new ProjectSettings(project);
        var service = new ProjectService(project);
        string engine = settings.ScannedEngine;
        string destination = "";
        string? warning = null;
        if (settings.Source.Length > 0)
        {
            try { destination = PackageInstaller.ResolveInstallDestination(project); }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
                warning = error.Message;
            }
        }

        var (pot, siblings) = service.GetGettextPoStatus();
        IReadOnlyList<TargetLanguageSlot> slots = [TargetLanguageSlot.DefaultOriginal];
        try { slots = service.DiscoverTargetLanguageSlots(password, cancellation); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or NotSupportedException)
        {
            warning ??= "تعذّر فحص فتحات اللغة. " + error.Message;
        }
        var plugin = engine.Equals("unity", StringComparison.OrdinalIgnoreCase)
            ? UnityClassicRtlPlugin.Inspect(project, cancellation) : null;
        var orphanedPatches = PackageInstaller.FindProjectPatches(settings, inspection, destination, cancellation);
        return new(destination, inspection, engine, pot, siblings, settings.GettextPoTarget,
            slots, settings.TargetLanguageSlot, plugin, settings.IncludeClassicUnityRtlPlugin,
            settings.GameMakerShapeArabic, warning, settings.ResolveUnrealDisplayOptions(), orphanedPatches);
    }
}
