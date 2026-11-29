using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;
using WorkTrace.Core.Tests.Signals;

namespace WorkTrace.Core.Tests.Privacy;

/// <summary>
/// Entertainment that is never work is private out of the box. YouTube is not on the list: it carries tutorials
/// too, and a private rule would make its videos impossible to assign to a topic.
/// </summary>
public class BuiltinEntertainmentTests
{
    private static readonly PrivacyPolicy Policy = new(BuiltinRules.All, false);

    [Theory]
    [InlineData("https://www.netflix.com/watch/81234567", "Serial – Netflix")]
    [InlineData("https://www.twitch.tv/jakiskanal", "jakiskanal – Twitch")]
    [InlineData("https://open.spotify.com/playlist/abc", "Playlista – Spotify")]
    public void An_entertainment_site_is_recorded_as_the_private_placeholder(string url, string title)
    {
        var signal = NormalizerKit.TryNormalize(NormalizerKit.Raw(SignalSource.BrowserTab, "chrome", title, (AttrKeys.Url, url)), Policy);

        NormalizerKit.AssertPlaceholder(signal, SignalSource.BrowserTab);
    }

    [Fact]
    public void The_spotify_desktop_player_is_private_so_track_titles_are_not_stored()
    {
        var signal = NormalizerKit.TryNormalize(NormalizerKit.Raw(SignalSource.Window, "spotify", "Wykonawca - Tytuł utworu"), Policy);

        NormalizerKit.AssertPlaceholder(signal, SignalSource.Window);
    }

    [Fact]
    public void A_youtube_video_stays_in_triage_so_a_tutorial_can_be_assigned_to_a_topic()
    {
        var signal = NormalizerKit.Normalize(
            NormalizerKit.Raw(SignalSource.BrowserTab, "chrome", "KiCad 9 – prowadzenie ścieżek różnicowych - YouTube",
                (AttrKeys.Url, "https://www.youtube.com/watch?v=abc123")),
            Policy);

        Assert.Equal(PrivacyClass.Unknown, signal.Privacy);
        Assert.Equal("youtube.com", signal.Attr(AttrKeys.Domain));
        Assert.Contains("KiCad", signal.DisplayName);
        Assert.DoesNotContain(BuiltinRules.All, rule => rule.Pattern.Contains("youtu", StringComparison.Ordinal));
    }

    [Fact]
    public void The_list_is_versioned_so_existing_databases_receive_only_what_is_new()
    {
        var added = BuiltinRules.AddedAfter(1);

        Assert.Equal(
            new[] { "netflix.com", "twitch.tv", "spotify.com", "spotify" },
            added.Select(rule => rule.Pattern));
        Assert.All(added, rule => Assert.Equal(RuleAction.MarkPrivate, rule.Action));
        Assert.Empty(BuiltinRules.AddedAfter(BuiltinRules.Version));
        Assert.Equal(BuiltinRules.All.Count, BuiltinRules.AddedAfter(0).Count);
    }
}
