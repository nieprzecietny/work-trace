using System.Drawing;
using WorkTrace.App.Hosting;
using WorkTrace.App.Tray;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tests.Tray;

/// <summary>
/// The card that asks what to do about a program on the dashboard port. Built and drawn off screen for an invented
/// program; the pictures land in <c>.artifacts/tray/</c> for review.
/// </summary>
public sealed class PortConflictFormTests
{
    private static readonly PortHolder Holder = new(4321, "acme-sync", CanClose: true);
    private static readonly PortConflict Conflict = new(41000, PortBlock.Program, Holder);

    private static PortConflictForm Form(PopupTheme? theme = null, float scale = 1f, PortConflict? conflict = null) =>
        new(conflict ?? Conflict, theme ?? PopupTheme.Light, scale);

    [Fact]
    public void The_texts_name_the_port_the_program_and_what_each_answer_costs()
    {
        Assert.Equal("Port 41000 jest zajęty", PortConflictForm.Title(Conflict));
        Assert.Equal("Trzyma go program acme-sync (PID 4321).", PortConflictForm.Subtitle(Holder));
        Assert.Equal("Zamknij acme-sync", PortConflictForm.CloseText(Holder));
        Assert.Equal("Bez odpowiedzi: inny port za 30 s", PortConflictForm.Countdown(PortConflictForm.AutoClose));
        Assert.Equal("Bez odpowiedzi: inny port za 1 s", PortConflictForm.Countdown(TimeSpan.FromMilliseconds(200)));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Everything_lies_inside_the_card_in_reading_order_at_every_scale(float scale) => TrayRender.OnSta(() =>
    {
        using var form = Form(scale: scale);
        var card = new Rectangle(Point.Empty, form.ClientSize);

        Assert.Equal((int)MathF.Round(372 * scale), card.Width);
        Assert.All(form.Controls.Cast<WinForms.Control>(), control => Assert.True(card.Contains(control.Bounds), control.AccessibleName));

        // The cross, then closing the program, then another port; nothing touches.
        Assert.True(form.CloseBox.Bottom < form.CloseRow.Top);
        Assert.True(form.OtherRow.Top > form.CloseRow.Bottom);
        Assert.True(form.OtherRow.Bottom < card.Bottom);
        Assert.Equal("Zamknij acme-sync, " + PortConflictForm.CloseContext, form.CloseRow.AccessibleName);
        Assert.Equal(PortConflictForm.OtherText + ", " + PortConflictForm.OtherContext, form.OtherRow.AccessibleName);
    });

    [Fact]
    public void A_conflict_without_a_holder_has_no_card() => TrayRender.OnSta(() =>
        Assert.Throws<ArgumentException>(() => new PortConflictForm(new PortConflict(51234, PortBlock.WindowsReservation), PopupTheme.Light, 1f)));

    [Fact]
    public void A_click_on_closing_the_program_answers_so_and_closes_the_card() => TrayRender.OnSta(() =>
    {
        var form = Form();

        form.CloseRow.PerformClick();

        Assert.Equal(PortChoice.CloseProgram, form.Choice);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void Another_port_and_the_cross_both_answer_another_port() => TrayRender.OnSta(() =>
    {
        var other = Form();
        var cross = Form();

        other.OtherRow.PerformClick();
        cross.CloseBox.PerformClick();

        Assert.Equal(PortChoice.UseAnotherPort, other.Choice);
        Assert.Equal(PortChoice.UseAnotherPort, cross.Choice);
        Assert.True(other.IsDisposed);
        Assert.True(cross.IsDisposed);
    });

    [Fact]
    public void A_click_in_the_first_moment_after_the_card_appears_is_ignored() => TrayRender.OnSta(() =>
    {
        var now = 10_000L;
        var form = Form();
        form.Ticks = () => now;
        form.Arm();

        now += (long)PortConflictForm.ClickGrace.TotalMilliseconds - 1;
        form.CloseRow.PerformClick();
        Assert.Equal(PortChoice.UseAnotherPort, form.Choice);
        Assert.False(form.IsDisposed);

        now += 1;
        form.CloseRow.PerformClick();
        Assert.Equal(PortChoice.CloseProgram, form.Choice);
        Assert.True(form.IsDisposed);
    });

    [Fact]
    public void Without_an_answer_the_card_closes_itself_with_another_port_but_not_under_the_pointer() => TrayRender.OnSta(() =>
    {
        var now = 10_000L;
        var form = Form();
        form.Ticks = () => now;
        form.Arm();

        // Ten minutes under the pointer: nothing runs out.
        now += 600_000;
        form.Advance(pointerOver: true);
        Assert.Equal(PortConflictForm.AutoClose, form.Remaining);

        now += 20_000;
        form.Advance(pointerOver: false);
        Assert.Equal(TimeSpan.FromSeconds(10), form.Remaining);
        Assert.False(form.IsDisposed);

        now += 10_000;
        form.Advance(pointerOver: false);
        Assert.True(form.IsDisposed);
        Assert.Equal(PortChoice.UseAnotherPort, form.Choice);
    });

    [Fact]
    public void The_card_is_drawn_in_the_theme_colours_with_closing_marked_as_the_risky_answer() => TrayRender.OnSta(() =>
    {
        foreach (var (colours, name) in new[] { (PopupTheme.Light, "light"), (PopupTheme.Dark, "dark") })
        {
            using var form = Form(colours);
            using var bitmap = TrayRender.Draw(form);

            Assert.Equal(form.ClientSize, bitmap.Size);
            Assert.Equal(colours.Card.ToArgb(), bitmap.GetPixel(bitmap.Width / 2, 4).ToArgb());

            Color Marker(ChoiceRow row) => bitmap.GetPixel(row.Left + 15, row.Top + (row.Height / 2));
            Assert.Equal(colours.Danger.ToArgb(), Marker(form.CloseRow).ToArgb());
            Assert.Equal(colours.Accent.ToArgb(), Marker(form.OtherRow).ToArgb());

            TrayRender.Save(bitmap, $"port-conflict-{name}");
        }
    });

    [Fact]
    public void Pictures_of_the_other_states_for_review() => TrayRender.OnSta(() =>
    {
        void Picture(string name, PortConflictForm form, Action<PortConflictForm>? prepare = null)
        {
            using (form)
            {
                prepare?.Invoke(form);
                using var bitmap = TrayRender.Draw(form);
                Assert.Equal(form.ClientSize, bitmap.Size);
                TrayRender.Save(bitmap, name);
            }
        }

        var longName = new PortConflict(41000, PortBlock.Program, new PortHolder(123456, "globex-synchronizacja-dokumentow-w-tle-serwis-pomocniczy", CanClose: true));

        Picture("port-conflict-hover", Form(), form => form.CloseRow.Hot = true);
        Picture("port-conflict-dark-hover", Form(PopupTheme.Dark), form => form.OtherRow.Hot = true);
        Picture("port-conflict-long-name", Form(conflict: longName), form => form.CloseBox.Hot = true);
        Picture("port-conflict-half-time", Form(), form =>
        {
            var now = 0L;
            form.Ticks = () => now;
            form.Arm();
            now = 15_000;
            form.Advance(pointerOver: false);
        });
        Picture("port-conflict-150", Form(scale: 1.5f));
        Picture("port-conflict-dark-200", Form(PopupTheme.Dark, scale: 2f));
    });
}
