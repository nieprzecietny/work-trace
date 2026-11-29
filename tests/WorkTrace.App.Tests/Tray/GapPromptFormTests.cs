using System.Drawing;
using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Model;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tests.Tray;

/// <summary>
/// The card that asks what an away period was. Built and drawn off screen on synthetic topics; the pictures land
/// in <c>.artifacts/tray/</c> for review.
/// </summary>
public sealed class GapPromptFormTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 11, 10, 0, TimeSpan.Zero);
    private static readonly GapCandidate Gap = new(T0, T0.AddMinutes(75));

    private static readonly Topic[] Topics =
    [
        new() { Id = 1, Name = "acme", Color = "#d9480f" },
        new() { Id = 2, ParentId = 1, Name = "Modernizacja sieci" },
        new() { Id = 3, ParentId = 2, Name = "Konfiguracja VPN" },
        new() { Id = 4, Name = "globex", Color = "#2f9e44" },
        new() { Id = 5, ParentId = 4, Name = "Sterownik pompy – płytka rev. C", Color = "#7048e8" },
        new() { Id = 6, Name = "Administracja" },
        new() { Id = 7, ParentId = 4, Name = "Przegląd i regeneracja zasilaczy laboratoryjnych w hali produkcyjnej nr 2" },
    ];

    private static readonly TopicTree Tree = new(Topics);

    private static GapChoice Choice(long id) => GapChoice.For(Tree, Topics.Single(t => t.Id == id));

    private static List<GapChoice> Choices(params long[] ids) => [.. ids.Select(Choice)];

    private sealed class Recorder
    {
        public List<long?> Chosen { get; } = [];

        public Exception? Failure { get; set; }

        public int GapsPageOpened { get; private set; }

        public Task ChooseAsync(long? topicId)
        {
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            Chosen.Add(topicId);
            return Task.CompletedTask;
        }

        public void OpenGaps() => GapsPageOpened++;
    }

    private static GapPromptForm Form(Recorder recorder, IReadOnlyList<GapChoice> choices, PopupTheme? theme = null, float scale = 1f, bool gapsPage = true) =>
        new(Gap, choices, recorder.ChooseAsync, gapsPage ? recorder.OpenGaps : null, theme ?? PopupTheme.Light, scale);

    [Fact]
    public void A_choice_shows_the_topic_with_the_names_above_it_and_the_nearest_colour()
    {
        var nested = Choice(3);
        var own = Choice(5);
        var root = Choice(6);

        Assert.Equal((3, "Konfiguracja VPN", "acme › Modernizacja sieci"), (nested.TopicId, nested.Name, nested.Context));
        Assert.Equal(Color.FromArgb(0xd9, 0x48, 0x0f).ToArgb(), nested.Color!.Value.ToArgb());
        Assert.Equal("globex", own.Context);
        Assert.Equal(Color.FromArgb(0x70, 0x48, 0xe8).ToArgb(), own.Color!.Value.ToArgb());
        Assert.Equal((null, null), (root.Context, root.Color));
    }

    [Fact]
    public void A_topic_the_tree_does_not_know_yet_is_offered_by_its_name()
    {
        var choice = GapChoice.For(new TopicTree([]), new Topic { Id = 99, ParentId = 1, Name = "Nowy temat", Color = "nie-kolor" });

        Assert.Equal(("Nowy temat", null, null), (choice.Name, choice.Context, choice.Color));
    }

    [Fact]
    public void The_texts_split_the_question_into_a_title_and_a_line_with_the_time_range()
    {
        var zone = TimeZoneInfo.Utc;

        Assert.Equal("Nie było Cię 1 h 15 min", GapPrompts.Title(Gap));
        Assert.Equal("11:10–12:25 · Co wtedy robiłeś?", GapPrompts.Subtitle(Gap, zone));
        Assert.Equal("Nie było Cię 1 h 15 min — co robiłeś?", GapPrompts.Question(Gap));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Everything_lies_inside_the_card_in_reading_order_at_every_scale(float scale) => TrayRender.OnSta(() =>
    {
        using var form = Form(new Recorder(), Choices(3, 5, 6, 7), scale: scale);
        var card = new Rectangle(Point.Empty, form.ClientSize);

        Assert.Equal((int)MathF.Round(372 * scale), card.Width);
        Assert.All(form.Controls.Cast<WinForms.Control>(), control => Assert.True(card.Contains(control.Bounds), control.AccessibleName));

        // Four topics and the break, top to bottom, none touching the next.
        Assert.Equal(5, form.Rows.Count);
        Assert.Equal(GapPromptForm.BreakText, form.Rows[^1].AccessibleName);
        for (var i = 1; i < form.Rows.Count; i++)
        {
            Assert.True(form.Rows[i].Top > form.Rows[i - 1].Bottom);
        }

        // A topic with a parent takes two lines, one without takes one.
        Assert.True(form.Rows[0].Height > form.Rows[2].Height);

        // The footer sits below the rows; its two buttons do not meet.
        Assert.True(form.OtherButton!.Top > form.Rows[^1].Bottom);
        Assert.Equal(form.OtherButton.Top, form.LaterButton.Top);
        Assert.True(form.OtherButton.Right < form.LaterButton.Left);
        Assert.True(form.CloseBox.Bottom < form.Rows[0].Top);
    });

    [Fact]
    public void At_most_four_topics_are_offered() => TrayRender.OnSta(() =>
    {
        using var form = Form(new Recorder(), Choices(3, 5, 6, 7, 1, 2));

        Assert.Equal(GapPromptForm.MaxTopics + 1, form.Rows.Count);
    });

    [Fact]
    public void A_click_on_a_topic_books_it_and_closes_the_card() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var form = Form(recorder, Choices(3, 5));

        form.Rows[1].PerformClick();

        Assert.Equal([5], recorder.Chosen);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void A_click_on_the_break_books_a_break() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var form = Form(recorder, Choices(3));

        form.Rows[^1].PerformClick();

        Assert.Equal([null], recorder.Chosen);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void Later_and_the_cross_close_the_card_without_booking_anything() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var later = Form(recorder, Choices(3));
        var cross = Form(recorder, Choices(3));

        later.LaterButton.PerformClick();
        cross.CloseBox.PerformClick();

        Assert.Empty(recorder.Chosen);
        Assert.Equal(0, recorder.GapsPageOpened);
        Assert.True(later.IsDisposed);
        Assert.True(cross.IsDisposed);
    });

    [Fact]
    public void Another_topic_opens_the_gaps_page_and_closes_the_card() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var form = Form(recorder, []);

        form.OtherButton!.PerformClick();

        Assert.Equal(1, recorder.GapsPageOpened);
        Assert.Empty(recorder.Chosen);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void Without_a_way_to_open_the_gaps_page_the_link_is_not_shown() => TrayRender.OnSta(() =>
    {
        using var form = Form(new Recorder(), Choices(3), gapsPage: false);

        Assert.Null(form.OtherButton);
    });

    [Fact]
    public void A_click_in_the_first_moment_after_the_card_appears_is_ignored() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var now = 10_000L;
        var form = Form(recorder, Choices(3));
        form.Ticks = () => now;
        form.Arm();

        now += (long)GapPromptForm.ClickGrace.TotalMilliseconds - 1;
        form.Rows[0].PerformClick();
        form.OtherButton!.PerformClick();
        Assert.Empty(recorder.Chosen);
        Assert.Equal(0, recorder.GapsPageOpened);
        Assert.False(form.IsDisposed);

        now += 1;
        form.Rows[0].PerformClick();
        Assert.Equal([3], recorder.Chosen);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void The_card_closes_itself_after_the_timeout_but_not_under_the_pointer() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder();
        var now = 10_000L;
        var form = Form(recorder, Choices(3));
        form.Ticks = () => now;
        form.Arm();

        // Ten minutes under the pointer: nothing runs out.
        now += 600_000;
        form.Advance(pointerOver: true);
        Assert.Equal(GapPromptForm.AutoClose, form.Remaining);

        now += 60_000;
        form.Advance(pointerOver: false);
        Assert.Equal(GapPromptForm.AutoClose - TimeSpan.FromMinutes(1), form.Remaining);
        Assert.False(form.IsDisposed);

        now += 60_000;
        form.Advance(pointerOver: false);
        Assert.True(form.IsDisposed);
        Assert.Empty(recorder.Chosen);
    });

    [Fact]
    public void A_failed_save_keeps_the_card_open_and_says_so() => TrayRender.OnSta(() =>
    {
        var recorder = new Recorder { Failure = new IOException("disk") };
        using var form = Form(recorder, Choices(3, 5));
        var height = form.ClientSize.Height;

        form.Rows[0].PerformClick();

        Assert.False(form.IsDisposed);
        Assert.Equal(GapPromptForm.SaveFailedText, form.Error);
        Assert.True(form.ClientSize.Height > height);
        Assert.True(new Rectangle(Point.Empty, form.ClientSize).Contains(form.LaterButton.Bounds));

        // The next click works again.
        recorder.Failure = null;
        form.Rows[1].PerformClick();
        Assert.Equal([5], recorder.Chosen);
    });

    [Fact]
    public void The_card_is_drawn_in_the_theme_colours_with_each_topic_in_its_own() => TrayRender.OnSta(() =>
    {
        foreach (var (theme, name) in new[] { (PopupTheme.Light, "light"), (PopupTheme.Dark, "dark") })
        {
            using var form = Form(new Recorder(), Choices(3, 5, 6), theme);
            using var bitmap = TrayRender.Draw(form);

            Assert.Equal(form.ClientSize, bitmap.Size);
            Assert.Equal(theme.Card.ToArgb(), bitmap.GetPixel(bitmap.Width / 2, 4).ToArgb());

            // The marker of a row: the topic's colour, the accent for a topic without one, a hollow ring for the break.
            Color Marker(ChoiceRow row) => bitmap.GetPixel(row.Left + 15, row.Top + (row.Height / 2));
            Assert.Equal(Color.FromArgb(0xd9, 0x48, 0x0f).ToArgb(), Marker(form.Rows[0]).ToArgb());
            Assert.Equal(Color.FromArgb(0x70, 0x48, 0xe8).ToArgb(), Marker(form.Rows[1]).ToArgb());
            Assert.Equal(theme.Accent.ToArgb(), Marker(form.Rows[2]).ToArgb());
            Assert.Equal(theme.Card.ToArgb(), Marker(form.Rows[3]).ToArgb());

            TrayRender.Save(bitmap, $"gap-prompt-{name}");
        }
    });

    [Fact]
    public void Pictures_of_the_other_states_for_review() => TrayRender.OnSta(() =>
    {
        void Picture(string name, GapPromptForm form, Action<GapPromptForm>? prepare = null)
        {
            using (form)
            {
                prepare?.Invoke(form);
                using var bitmap = TrayRender.Draw(form);
                Assert.Equal(form.ClientSize, bitmap.Size);
                TrayRender.Save(bitmap, name);
            }
        }

        Picture("gap-prompt-hover", Form(new Recorder(), Choices(3, 5, 6)), form => form.Rows[1].Hot = true);
        Picture("gap-prompt-dark-hover", Form(new Recorder(), Choices(3, 5, 6), PopupTheme.Dark), form =>
        {
            form.Rows[0].Hot = true;
            form.LaterButton.Hot = true;
        });
        Picture("gap-prompt-no-topics", Form(new Recorder(), []), form => form.OtherButton!.Hot = true);
        Picture("gap-prompt-long-names", Form(new Recorder(), Choices(7, 5, 3, 6)), form => form.CloseBox.Hot = true);
        Picture("gap-prompt-error", Form(new Recorder(), Choices(3, 5)), form => form.ShowError(GapPromptForm.SaveFailedText));
        Picture("gap-prompt-150", Form(new Recorder(), Choices(3, 5, 6), scale: 1.5f), form => form.Rows[0].Hot = true);
        Picture("gap-prompt-dark-200", Form(new Recorder(), Choices(3, 5, 6), PopupTheme.Dark, scale: 2f));
    });
}
