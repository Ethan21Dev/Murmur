using Murmur.Core.Hotkeys;

namespace Murmur.Core.Tests;

public class HotkeyTests
{
    [Fact]
    public void Default_is_alt_backtick()
    {
        Assert.Equal("Alt+Oem3", Hotkey.Default.ToStorageString());
        Assert.Equal("Alt + `", Hotkey.Default.ToDisplayString());
        Assert.True(Hotkey.Default.IsValid);
    }

    [Theory]
    [InlineData("Alt+Oem3", Modifiers.Alt, VirtualKeys.Oem3)]
    [InlineData("alt + `", Modifiers.Alt, VirtualKeys.Oem3)]
    [InlineData("Alt+~", Modifiers.Alt, VirtualKeys.Oem3)]
    [InlineData("Ctrl+Shift+F9", Modifiers.Ctrl | Modifiers.Shift, VirtualKeys.F1 + 8)]
    [InlineData("Win+Space", Modifiers.Win, VirtualKeys.Space)]
    [InlineData("Ctrl+Alt+d", Modifiers.Ctrl | Modifiers.Alt, 'D')]
    [InlineData("F13", Modifiers.None, VirtualKeys.F1 + 12)]
    [InlineData("Control+VKE2", Modifiers.Ctrl, 0xE2)]
    public void Parses(string text, Modifiers mods, int key)
    {
        Assert.True(Hotkey.TryParse(text, out var h));
        Assert.Equal(new Hotkey(mods, key), h);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Alt")]
    [InlineData("Alt+Alt+Oem3")]
    [InlineData("Alt+A+B")]
    [InlineData("Alt+Nope")]
    [InlineData("Alt++")]
    [InlineData("F25")]
    public void Rejects_bad_text(string text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Storage_text_round_trips()
    {
        foreach (var t in new[] { "Alt+Oem3", "Ctrl+Shift+F9", "Win+Space", "Ctrl+Alt+D", "F13", "Ctrl+VKE2" })
        {
            Assert.True(Hotkey.TryParse(t, out var h));
            Assert.Equal(t, h.ToStorageString());
        }
    }

    [Theory]
    [InlineData("Oem3")]            // plain backtick would stop typing it
    [InlineData("A")]
    [InlineData("Shift+A")]         // Shift+A is just a capital A
    [InlineData("Alt+VK12")]        // Alt as the main key
    public void Invalid_chords_explain_why(string text)
    {
        Assert.True(Hotkey.TryParse(text, out var h));
        Assert.NotNull(h.Validate());
    }

    [Fact]
    public void Escape_cannot_be_the_hotkey()
    {
        Assert.NotNull(new Hotkey(Modifiers.Ctrl, VirtualKeys.Escape).Validate());
    }

    [Theory]
    [InlineData("F9")]
    [InlineData("Pause")]
    [InlineData("Shift+F9")]
    public void Function_keys_may_stand_alone(string text)
    {
        Assert.True(Hotkey.TryParse(text, out var h));
        Assert.Null(h.Validate());
    }
}
