using System.Text.Json;
using Ungenuity.Core.Models;
using Ungenuity.Core.Models.Shortcuts;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Tests;

public sealed class ShortcutTriggerValidationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"ShortcutValidation_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.V, ShortcutModifiers.None, "V")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Space, ShortcutModifiers.None, "Space")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.D5, ShortcutModifiers.None, "5")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemTilde, ShortcutModifiers.None, "`")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.D, ShortcutModifiers.Ctrl | ShortcutModifiers.Alt, "Ctrl + Alt + D")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.F13, ShortcutModifiers.Shift | ShortcutModifiers.Win, "Shift + Win + F13")]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Pause, ShortcutModifiers.None, "Pause")]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseMiddle, ShortcutModifiers.None, "Middle Click")]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1, ShortcutModifiers.None, "Mouse4")]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseX2, ShortcutModifiers.Ctrl, "Ctrl + Mouse5")]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseMiddle, ShortcutModifiers.Alt | ShortcutModifiers.Shift, "Alt + Shift + Middle Click")]
    public void Validate_AllowsValidZeroOneAndTwoModifierTriggers_AndFormatsDisplayString(
        ShortcutInputKind inputKind,
        ShortcutKey key,
        ShortcutModifiers modifiers,
        string expectedDisplay)
    {
        var trigger = new ShortcutTrigger(inputKind, key, modifiers);

        ShortcutValidationResult result = trigger.Validate();

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.True(trigger.IsValid);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(expectedDisplay, trigger.ToDisplayString());
    }

    [Theory]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.V, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.D0, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.D9, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Space, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Enter, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Tab, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Backspace, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemMinus, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemPlus, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemOpenBrackets, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemCloseBrackets, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemSemicolon, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemQuotes, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemComma, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemPeriod, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemQuestion, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemPipe, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.OemTilde, ShortcutModifiers.None, true)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.V, ShortcutModifiers.Ctrl, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Space, ShortcutModifiers.Alt, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.F5, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.F24, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.NumPad0, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Insert, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Delete, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Home, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.End, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.PageUp, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.PageDown, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Pause, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.ScrollLock, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.PrintScreen, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.Up, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseMiddle, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1, ShortcutModifiers.None, false)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.MouseX2, ShortcutModifiers.None, false)]
    public void IsBareTypingKey_ClassifiesCorrectly(
        ShortcutInputKind inputKind,
        ShortcutKey key,
        ShortcutModifiers modifiers,
        bool expected)
    {
        var trigger = new ShortcutTrigger(inputKind, key, modifiers);

        Assert.Equal(expected, trigger.IsBareTypingKey);
    }

    [Theory]
    [InlineData(ShortcutModifiers.Ctrl | ShortcutModifiers.Alt | ShortcutModifiers.Shift)]
    [InlineData(ShortcutModifiers.Ctrl | ShortcutModifiers.Alt | ShortcutModifiers.Win)]
    [InlineData(ShortcutModifiers.Ctrl | ShortcutModifiers.Alt | ShortcutModifiers.Shift | ShortcutModifiers.Win)]
    public void Validate_RejectsThreeOrMoreModifiers(ShortcutModifiers modifiers)
    {
        var trigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.D, modifiers);

        ShortcutValidationResult result = trigger.Validate();

        Assert.False(result.IsValid);
        Assert.Contains("at most 2 modifiers", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_RejectsUnknownModifierBits()
    {
        var trigger = new ShortcutTrigger(
            ShortcutInputKind.Keyboard,
            ShortcutKey.A,
            (ShortcutModifiers)0x10);

        Assert.False(trigger.Validate().IsValid);
    }

    [Theory]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.MouseMiddle)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.MouseX1)]
    [InlineData(ShortcutInputKind.Keyboard, ShortcutKey.MouseX2)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.A)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.F1)]
    [InlineData(ShortcutInputKind.MouseButton, ShortcutKey.Space)]
    public void Validate_RejectsMismatchedInputKindAndKey(ShortcutInputKind inputKind, ShortcutKey key)
    {
        var trigger = new ShortcutTrigger(inputKind, key, ShortcutModifiers.None);

        Assert.False(trigger.Validate().IsValid);
    }

    [Theory]
    [InlineData(0x00)] // None
    [InlineData(0x01)] // VK_LBUTTON
    [InlineData(0x02)] // VK_RBUTTON
    [InlineData(0x10)] // VK_SHIFT
    [InlineData(0x11)] // VK_CONTROL
    [InlineData(0x12)] // VK_MENU
    [InlineData(0x1B)] // VK_ESCAPE
    [InlineData(0x5B)] // VK_LWIN
    [InlineData(0x5C)] // VK_RWIN
    [InlineData(0xA0)] // VK_LSHIFT
    [InlineData(0xA1)] // VK_RSHIFT
    [InlineData(0xA2)] // VK_LCONTROL
    [InlineData(0xA3)] // VK_RCONTROL
    [InlineData(0xA4)] // VK_LMENU
    [InlineData(0xA5)] // VK_RMENU
    public void ShortcutKey_ExplicitlyExcludesForbiddenKeys(int forbiddenCode)
    {
        var key = (ShortcutKey)forbiddenCode;
        Assert.False(Enum.IsDefined(key));

        var trigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, key, ShortcutModifiers.None);
        Assert.False(trigger.Validate().IsValid);
    }

    [Fact]
    public void ShortcutActionExtensions_AssignsHoldOnlyToPushToMuteMic()
    {
        Assert.Equal(6, ShortcutActionExtensions.AllActions.Count);
        Assert.Equal(ShortcutActivationMode.Hold, ShortcutAction.PushToMuteMic.GetActivationMode());
        Assert.Equal(ShortcutActivationMode.Toggle, ShortcutAction.ToggleMicMute.GetActivationMode());
        Assert.Equal(ShortcutActivationMode.Toggle, ShortcutAction.ToggleSidetone.GetActivationMode());
        Assert.Equal(ShortcutActivationMode.Toggle, ShortcutAction.ToggleEqBypass.GetActivationMode());
        Assert.Equal(ShortcutActivationMode.Toggle, ShortcutAction.ToggleRnNoise.GetActivationMode());
        Assert.Equal(ShortcutActivationMode.Toggle, ShortcutAction.ToggleSpatialAudio.GetActivationMode());
    }

    [Fact]
    public void AppSettings_ShortcutDefaultsAndJsonRoundTrip_PreserveBindingsWhenDisabled()
    {
        // Legacy v2.2.1 settings JSON without "shortcuts" property must deserialize cleanly.
        string legacyPath = Path.Combine(_tempDir, "legacy.json");
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(legacyPath, """
        {
          "startMinimizedToTray": false,
          "checkForUpdatesAutomatically": true,
          "skippedUpdateVersion": "2.2.0"
        }
        """);

        AppSettings legacyLoaded = new JsonAppSettingsStore(legacyPath).Load();
        Assert.False(legacyLoaded.StartMinimizedToTray);
        Assert.NotNull(legacyLoaded.Shortcuts);
        Assert.False(legacyLoaded.Shortcuts.Enabled);
        Assert.False(legacyLoaded.Shortcuts.AudioCuesEnabled);
        Assert.Empty(legacyLoaded.Shortcuts.Bindings);

        // Explicitly null "shortcuts" or "bindings" also falls back to safe non-null defaults.
        AppSettings? nullNested = JsonSerializer.Deserialize<AppSettings>("""
        {
          "shortcuts": { "enabled": false, "bindings": null }
        }
        """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(nullNested);
        Assert.False(nullNested.Shortcuts.Enabled);
        Assert.Empty(nullNested.Shortcuts.Bindings);

        // Round-trip populated bindings with master switch Enabled = false.
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        var store = new JsonAppSettingsStore(settingsPath);
        var bindings = new ShortcutBinding[]
        {
            new(ShortcutAction.ToggleMicMute, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M, ShortcutModifiers.Ctrl | ShortcutModifiers.Shift)),
            new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1)),
            new(ShortcutAction.ToggleSpatialAudio, null, IsEnabled: false),
        };

        store.Save(new AppSettings
        {
            Shortcuts = new ShortcutSettings
            {
                Enabled = false,
                AudioCuesEnabled = true,
                Bindings = bindings,
            },
        });

        AppSettings reloaded = new JsonAppSettingsStore(settingsPath).Load();
        Assert.False(reloaded.Shortcuts.Enabled);
        Assert.True(reloaded.Shortcuts.AudioCuesEnabled);
        Assert.Equal(3, reloaded.Shortcuts.Bindings.Count);
        Assert.Equal(bindings[0], reloaded.Shortcuts.Bindings[0]);
        Assert.Equal(bindings[1], reloaded.Shortcuts.Bindings[1]);
        Assert.Equal(bindings[2], reloaded.Shortcuts.Bindings[2]);
    }
}
