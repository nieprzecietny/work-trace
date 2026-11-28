using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

public sealed class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+T", HotkeyModifiers.Control | HotkeyModifiers.Alt, 'T')]
    [InlineData("ctrl + alt + t", HotkeyModifiers.Control | HotkeyModifiers.Alt, 'T')]
    [InlineData("Control+Shift+5", HotkeyModifiers.Control | HotkeyModifiers.Shift, '5')]
    [InlineData("Win+F9", HotkeyModifiers.Win, 0x78)]
    [InlineData("Alt+F24", HotkeyModifiers.Alt, 0x87)]
    [InlineData("Ctrl+Alt+Space", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20)]
    [InlineData("Shift+NumPad7", HotkeyModifiers.Shift, 0x67)]
    [InlineData("Alt+Shift+Ctrl+Win+Pause", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, 0x13)]
    public void Parses_valid_combinations(string text, HotkeyModifiers modifiers, int vk)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(modifiers, hotkey.Value.Modifiers);
        Assert.Equal(vk, hotkey.Value.VirtualKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("T")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Alt+T+U")]
    [InlineData("Ctrl+Ctrl+T")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl++")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Hyper+T")]
    public void Rejects_invalid_combinations(string? text)
    {
        Assert.False(Hotkey.TryParse(text, out _));
    }

    [Theory]
    [InlineData("ctrl+alt+t", "Ctrl+Alt+T")]
    [InlineData("shift+win+f5", "Shift+Win+F5")]
    [InlineData("Alt+Ctrl+Space", "Ctrl+Alt+Space")]
    public void Formats_canonically(string text, string expected)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(expected, hotkey.Value.ToString());
        Assert.True(Hotkey.TryParse(hotkey.Value.ToString(), out var again));
        Assert.Equal(hotkey, again);
    }

    [Fact]
    public void Default_setting_is_valid()
    {
        Assert.True(Hotkey.TryParse(new TrackerSettings().ManualTimerHotkey, out _));
    }

    [Fact]
    public void Quick_pick_lists_recent_first_and_filters_by_all_terms()
    {
        var topics = new[]
        {
            new Topic { Id = 1, Name = "acme", Code = "ACME" },
            new Topic { Id = 2, Name = "Konfiguracja VPN", ParentId = 1 },
            new Topic { Id = 3, Name = "globex" },
            new Topic { Id = 4, Name = "Projekt PCB", ParentId = 3 },
            new Topic { Id = 5, Name = "stary", Archived = true },
        };
        var tree = new TopicTree(topics);

        var items = QuickPickItem.Build(tree, [topics[3]]);

        Assert.Equal([4L, 1, 2, 3], items.Select(i => i.Topic.Id));
        Assert.True(items[0].IsRecent);
        Assert.StartsWith("★", items[0].ToString());
        Assert.Equal("globex / Projekt PCB", items[0].Path);
        Assert.Equal([4L], QuickPickItem.Filter(items, "glob pcb").Select(i => i.Topic.Id));
        Assert.Equal([1L, 2], QuickPickItem.Filter(items, "acme").Select(i => i.Topic.Id));
        Assert.Equal([2L], QuickPickItem.Filter(items, "KONFIG").Select(i => i.Topic.Id));
        Assert.Equal(4, QuickPickItem.Filter(items, "  ").Count);
    }
}
