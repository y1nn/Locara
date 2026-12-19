using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class UnrealTextDetectorTests
{
    [Fact]
    public void QuotedCallsRequireDialogueEvidenceForHighConfidence()
    {
        var line = Row("Line", "L1", "<b>Don't leave me here!</b>");
        var matching = Row("", "Q1", "«<text style=\"Example\">DON’T   leave me here!</>»", "paklocres");
        var unmatched = Row("", "Q2", "„Could you come back tomorrow?“", "ust");
        var japaneseLine = Row("Dialogue", "J1", "ここから離れてください。");
        var japaneseCall = Row("", "J2", "「ここから離れてください」", "pakst");
        var preview = Row("SettingsSubtitlePreview", "P1", "This only appears in preview.");
        var previewCopy = Row("", "P2", "\"This only appears in preview.\"");

        var result = UnrealTextDetector.Detect([line, matching, unmatched, japaneseLine, japaneseCall, preview, previewCopy]);

        Assert.Equal(new(UnrealDetectionKind.Call, UnrealDetectionConfidence.High, "matched-dialogue"), result[matching.Id]);
        Assert.Equal(UnrealDetectionConfidence.Review, result[unmatched.Id].Confidence);
        Assert.Equal(UnrealDetectionConfidence.High, result[japaneseCall.Id].Confidence);
        Assert.Equal(UnrealDetectionConfidence.Review, result[previewCopy.Id].Confidence);
        Assert.DoesNotContain(line.Id, result.Keys);
        Assert.DoesNotContain(japaneseLine.Id, result.Keys);
        Assert.DoesNotContain(preview.Id, result.Keys);
    }

    [Fact]
    public void KnownSpeakerNeedsMetadataOrStrongCorroborationForHighConfidence()
    {
        var known = Row("Characters", "C1", "نور");
        var supported = Row("NpcRoster", "N1", "نور", "pakst");
        var weak = Row("", "N2", "نور");
        var blocked = Row("Settings", "N3", "نور", "ust");
        var unrelatedName = Row("", "N4", "سلمى");

        var result = UnrealTextDetector.Detect([known, supported, weak, blocked, unrelatedName]);

        Assert.Equal(new(UnrealDetectionKind.Speaker, UnrealDetectionConfidence.High, "confirmed-speaker"), result[supported.Id]);
        Assert.Equal(new(UnrealDetectionKind.Speaker, UnrealDetectionConfidence.Review, "known-name"), result[weak.Id]);
        Assert.DoesNotContain(known.Id, result.Keys);
        Assert.DoesNotContain(blocked.Id, result.Keys);
        Assert.DoesNotContain(unrelatedName.Id, result.Keys);
    }

    [Fact]
    public void DuplicatedNamesNeedDistinctDirectAddresses()
    {
        var alexOne = Row("", "A1", "Alex");
        var alexTwo = Row("", "A2", "Alex", "pakst");
        var samOne = Row("", "S1", "Sam");
        var samTwo = Row("", "S2", "Sam");
        var wait = Row("", "W1", "Wait");
        var units = new[]
        {
            Row("Line", "L1", "Alex, are you there?"),
            Row("Dialogue", "L2", "Wait, Alex!", "paklocres"),
            Row("Subtitles", "L3", "Sam, may I come in?"),
            Row("Line", "L4", "<b>Sam, may I come in?</b>"),
            Row("Line", "L5", "Wait, could you stay?"),
            alexOne, alexTwo, samOne, samTwo, wait
        };

        var result = UnrealTextDetector.Detect(units);
        Assert.Equal(new(UnrealDetectionKind.Speaker, UnrealDetectionConfidence.High, "repeated-vocative"), result[alexOne.Id]);
        Assert.Equal(result[alexOne.Id], result[alexTwo.Id]);
        Assert.Equal(new(UnrealDetectionKind.Speaker, UnrealDetectionConfidence.Review, "vocative"), result[samOne.Id]);
        Assert.Equal(result[samOne.Id], result[samTwo.Id]);
        Assert.DoesNotContain(wait.Id, result.Keys);
        Assert.Equal(result.OrderBy(item => item.Key), UnrealTextDetector.Detect(units.Reverse()).OrderBy(item => item.Key));
    }

    [Fact]
    public void UnrelatedMetadataAndTemplateValuesAreExcludedEvenWithMatchingDialogue()
    {
        const string spoken = "You must leave before sunrise.";
        var units = new[]
        {
            Row("Line", "L1", spoken), Row("StoryBlurbs", "B1", $"\"{spoken}\""),
            Row("", "AudioSettings", $"\"{spoken}\""), Row("TutorialText", "T1", $"\"{spoken}\""),
            Row("Lore", "P1", $"\"{spoken}\""), Row("", "Description_Long", $"\"{spoken}\""),
            Row("", "Q1", "\"Meet {PlayerName} tomorrow.\""), Row("", "Q2", "\"12.50\""),
            Row("", "Q3", "\"Start\"")
        };

        Assert.Empty(UnrealTextDetector.Detect(units));
    }

    [Fact]
    public void MetadataHelpsWithoutBypassingControlsOrConfusingWordBoundaries()
    {
        const string spoken = "We'll start inside.";
        var result = UnrealTextDetector.Detect([
            Row("Dialogue", "Line1", spoken), Row("RadioCalls", "A", spoken, "pakst"),
            Row("Phone", "B", "Can you hear this?"), Row("NpcRoster", "C", "Salma"),
            Row("", "D", "\"Well start inside.\""), Row("", "E", "\"We'll start in side.\""),
            Row("Dialogue", "SubtitleSizeLabel", $"\"{spoken}\""), Row("", "Settings:Text", $"\"{spoken}\""),
            Row("", "Tutorial/Quote", $"\"{spoken}\""), Row("", "UI.Quote", $"\"{spoken}\""),
            Row("Phone", "BTN01", $"\"{spoken}\""), Row("NpcRoster", "NameLabel2", "Salma"),
            Row("Radio", "Clip", "\"Press ^Interact^ to answer.\""),
            Row("", "Q", "\"Find <PlayerName> tomorrow.\""), Row("", "broken", "\"Broken \uD800 text.\""),
            new Unit { Id = "malformed", Locator = "locres:900:Bad:Quote", Source = $"\"{spoken}\"" }
        ]);
        Assert.Equal(["A", "B", "C", "D", "E"], result.Keys.Order().ToArray());
        Assert.Equal(UnrealDetectionConfidence.High, result["A"].Confidence);
        Assert.Equal("call-metadata", result["B"].Reason);
        Assert.Equal("speaker-metadata", result["C"].Reason);
        Assert.All(result.Where(item => item.Key != "A"), item => Assert.Equal(UnrealDetectionConfidence.Review, item.Value.Confidence));
    }

    [Fact]
    public void CancellationIsCheckedBeforeAndDuringEnumeration()
    {
        using var cancellation = new CancellationTokenSource();
        IEnumerable<Unit> Rows()
        {
            yield return Row("Line", "L1", "We have to go home.");
            cancellation.Cancel();
            yield return Row("", "Q1", "\"We have to go home.\"");
        }

        Assert.Throws<OperationCanceledException>(() => UnrealTextDetector.Detect(Rows(), cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => UnrealTextDetector.Detect([], cancellation.Token));
    }

    private static Unit Row(string ns, string key, string source, string format = "locres")
    {
        const string path = "Localization/Table";
        string locator = format switch
        {
            "ust" => UnrealStringTableFormat.MakeLocator(ns, key),
            "pakst" => UnrealPakFormat.MakePakStringTableLocator(path + ".uasset", UnrealStringTableFormat.MakeLocator(ns, key)),
            "paklocres" => UnrealPakFormat.MakePakLocator(path + ".locres", UnrealLocresFormat.MakeLocator(ns, key)),
            _ => UnrealLocresFormat.MakeLocator(ns, key)
        };
        return new Unit { Id = key, Locator = locator, Path = path, Source = source };
    }
}
