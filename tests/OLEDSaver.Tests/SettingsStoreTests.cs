using System.IO;
using OLEDSaver.Input;
using OLEDSaver.Models;
using OLEDSaver.Services;
using OLEDSaver.ViewModels;
using Xunit;

namespace OLEDSaver.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OLEDSaverTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_missing_file_gives_the_defaults()
    {
        var store = new SettingsStore(_folder);

        AppSettings settings = store.Load();

        Assert.Equal(HotkeyDefinition.Default, settings.GetHotkey());
        Assert.False(settings.GetSecondaryHotkey().IsSet);
        Assert.Equal(DisplayTargetMode.AllDisplays, settings.DisplayTargetMode);
        Assert.True(settings.DismissOnKeyPress);
        Assert.True(settings.DismissOnMouseClick);
        // Movement is deliberately not a default trigger; see AppSettings.
        Assert.False(settings.DismissOnMouseMove);
        Assert.Equal(DismissTriggers.KeyPress | DismissTriggers.MouseClick, settings.GetDismissTriggers());
        Assert.True(settings.ShowHintOnBlackout);
        Assert.False(settings.KeepDisplaysAwake);
        Assert.False(settings.IdleBlackoutEnabled);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Settings_survive_a_round_trip()
    {
        var store = new SettingsStore(_folder);
        var saved = new AppSettings
        {
            DisplayTargetMode = DisplayTargetMode.SelectedDisplays,
            SelectedDisplayIds = { @"\\.\DISPLAY2" },
            DismissOnKeyPress = false,
            DismissOnMouseMove = false,
            MouseMoveThresholdPixels = 120,
            ShowHintOnBlackout = false,
            KeepDisplaysAwake = true,
            IdleBlackoutEnabled = true,
            IdleBlackoutMinutes = 25,
            SkipIdleBlackoutWhenFullscreen = false,
            StartWithWindows = true
        };
        saved.SetHotkey(new HotkeyDefinition(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x7B));

        store.Save(saved);
        AppSettings loaded = new SettingsStore(_folder).Load();

        Assert.Equal(new HotkeyDefinition(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x7B), loaded.GetHotkey());
        Assert.Equal(DisplayTargetMode.SelectedDisplays, loaded.DisplayTargetMode);
        Assert.Equal(new[] { @"\\.\DISPLAY2" }, loaded.SelectedDisplayIds);
        Assert.False(loaded.DismissOnKeyPress);
        Assert.False(loaded.DismissOnMouseMove);
        Assert.Equal(120, loaded.MouseMoveThresholdPixels);
        Assert.False(loaded.ShowHintOnBlackout);
        Assert.True(loaded.KeepDisplaysAwake);
        Assert.True(loaded.IdleBlackoutEnabled);
        Assert.Equal(25, loaded.IdleBlackoutMinutes);
        Assert.False(loaded.SkipIdleBlackoutWhenFullscreen);
        Assert.True(loaded.StartWithWindows);
    }

    [Fact]
    public void Existing_settings_keep_their_keyboard_shortcut_without_enabling_a_second()
    {
        var settings = SettingsStore.Deserialize("""{ "SchemaVersion": 2, "HotkeyModifiers": 3, "HotkeyVirtualKey": 68 }""");
        Assert.Equal("Ctrl + Alt + D", settings.GetHotkey().DisplayText);
        Assert.False(settings.GetSecondaryHotkey().IsSet);
    }

    [Fact]
    public void Either_slot_can_hold_a_controller_shortcut_including_a_controller_only_setup()
    {
        var store = new SettingsStore(_folder);
        var xinput = HotkeyDefinition.FromGamepad(GamepadButtons.Back | GamepadButtons.Start);
        var grips = HotkeyDefinition.FromGamepad(GamepadButtons.L4 | GamepadButtons.R4);
        using (var vm = new MainViewModel(store))
        {
            vm.Recording = RecordingSlot.Primary;
            Assert.True(vm.TryRecord(xinput));
            vm.Recording = RecordingSlot.SecondaryGrips;
            Assert.False(vm.TryRecord(new HotkeyDefinition(HotkeyModifiers.Shift, 0x21)));
            Assert.True(vm.TryRecord(grips));
            vm.Recording = RecordingSlot.None;
            vm.SetRegistrationState(false, false);
            vm.SetGamepadConnected(true);
            vm.SetSteamConnected(true);
            Assert.Empty(vm.HotkeyWarning);
            Assert.Equal($"{xinput.DisplayText} or Steam · L4 + R4", vm.ActiveHotkeyText);
        }

        Assert.Equal(xinput, store.Load().GetHotkey());
        Assert.Equal(grips, store.Load().GetSecondaryHotkey());
        using (var vm = new MainViewModel(store))
        {
            vm.ClearSecondaryHotkey();
            vm.Recording = RecordingSlot.PrimaryGrips;
            Assert.True(vm.TryRecord(grips));
        }

        Assert.Equal(grips, store.Load().GetHotkey());
        Assert.False(store.Load().GetSecondaryHotkey().IsSet);
    }

    [Fact]
    public void Steam_keyboard_layout_can_use_shift_page_up_alongside_an_existing_keyboard_shortcut()
    {
        var settings = SettingsStore.Deserialize("""
            { "HotkeyModifiers": 3, "HotkeyVirtualKey": 68, "SecondaryHotkeyModifiers": 4, "SecondaryHotkeyVirtualKey": 33 }
            """);
        Assert.Equal("Ctrl + Alt + D", settings.GetHotkey().DisplayText);
        Assert.Equal("Shift + Page Up", settings.GetSecondaryHotkey().DisplayText);
    }

    [Fact]
    public void Recording_shows_progress_and_a_duplicate_does_not_replace_the_saved_shortcut()
    {
        var store = new SettingsStore(_folder);
        var pad = HotkeyDefinition.FromGamepad(GamepadButtons.Back | GamepadButtons.Start);
        using (var vm = new MainViewModel(store))
        {
            vm.SetRegistrationState(true, false);
            vm.Recording = RecordingSlot.Secondary;
            Assert.StartsWith("Recording secondary", vm.StatusText);
            Assert.True(vm.TryRecord(pad));
            vm.Recording = RecordingSlot.None;
            vm.SetGamepadConnected(true);
            Assert.Contains(pad.DisplayText, vm.StatusText);

            vm.Recording = RecordingSlot.Secondary;
            Assert.False(vm.TryRecord(vm.Hotkey));
            Assert.Contains("already in use", vm.HotkeyWarning);
            vm.Recording = RecordingSlot.None;
            Assert.Equal(pad, vm.SecondaryHotkey);
            vm.SetGamepadConnected(false);
            Assert.DoesNotContain(pad.DisplayText, vm.StatusText);
        }

        Assert.Equal(pad, store.Load().GetSecondaryHotkey());
        using (var vm = new MainViewModel(store))
            vm.ClearSecondaryHotkey();
        Assert.False(store.Load().GetSecondaryHotkey().IsSet);
    }

    [Fact]
    public void Changing_or_clearing_the_second_slot_leaves_the_primary_alone()
    {
        var store = new SettingsStore(_folder);
        var settings = SettingsStore.CreateDefault();
        var keyboard = new HotkeyDefinition(HotkeyModifiers.Shift, 0x79);
        var pad = HotkeyDefinition.FromGamepad(GamepadButtons.Back | GamepadButtons.Start);
        Assert.False(pad.HasNoModifier);
        Assert.Equal("Gamepad · Start + Back", pad.DisplayText);

        foreach (var binding in new[] { keyboard, pad, keyboard, HotkeyDefinition.None })
        {
            settings.SetSecondaryHotkey(binding);
            store.Save(settings);
            settings = store.Load();
            Assert.Equal(HotkeyDefinition.Default, settings.GetHotkey());
            Assert.Equal(binding, settings.GetSecondaryHotkey());
            Assert.Equal(binding.VirtualKey, settings.SecondaryHotkeyVirtualKey);
            Assert.Equal((uint)binding.Buttons, settings.SecondaryGamepadButtons);
        }
    }

    [Theory]
    [InlineData("""{ "SecondaryHotkeyModifiers": 3, "SecondaryHotkeyVirtualKey": 66 }""")]
    [InlineData("""{ "SecondaryHotkeyVirtualKey": 162 }""")]
    [InlineData("""{ "SecondaryGamepadButtons": 1024 }""")]
    public void Invalid_or_duplicate_second_bindings_are_disabled(string json)
    {
        var settings = SettingsStore.Deserialize(json);
        Assert.Equal(HotkeyDefinition.Default, settings.GetHotkey());
        Assert.Equal(HotkeyDefinition.None, settings.GetSecondaryHotkey());
    }

    [Fact]
    public void Saving_twice_replaces_the_file_rather_than_appending()
    {
        var store = new SettingsStore(_folder);

        store.Save(new AppSettings { IdleBlackoutMinutes = 5 });
        store.Save(new AppSettings { IdleBlackoutMinutes = 7 });

        Assert.Equal(7, store.Load().IdleBlackoutMinutes);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_corrupt_file_falls_back_to_the_defaults_instead_of_throwing()
    {
        Directory.CreateDirectory(_folder);
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.SettingsFilePath, "{ this is not json");

        Assert.Equal(HotkeyDefinition.Default, store.Load().GetHotkey());
    }

    [Fact]
    public void Out_of_range_values_are_pulled_back_into_range()
    {
        AppSettings settings = SettingsStore.Deserialize("""
            {
              "MouseMoveThresholdPixels": 9000,
              "IdleBlackoutMinutes": -4,
              "DisplayTargetMode": "AllDisplays"
            }
            """);

        Assert.Equal(AppSettings.MaxMouseMoveThresholdPixels, settings.MouseMoveThresholdPixels);
        Assert.Equal(AppSettings.MinIdleBlackoutMinutes, settings.IdleBlackoutMinutes);
    }

    [Fact]
    public void A_hotkey_of_only_a_modifier_falls_back_to_the_default()
    {
        // 0xA2 is VK_LCONTROL: nothing RegisterHotKey can ever deliver.
        AppSettings settings = SettingsStore.Deserialize("""
            { "HotkeyModifiers": 2, "HotkeyVirtualKey": 162 }
            """);

        Assert.Equal(HotkeyDefinition.Default, settings.GetHotkey());
    }

    [Fact]
    public void Duplicate_and_blank_display_ids_are_dropped()
    {
        AppSettings settings = SettingsStore.Deserialize("""
            { "SelectedDisplayIds": ["\\\\.\\DISPLAY1", "\\\\.\\DISPLAY1", "  ", ""] }
            """);

        Assert.Equal(new[] { @"\\.\DISPLAY1" }, settings.SelectedDisplayIds);
    }

    [Fact]
    public void An_unknown_display_mode_falls_back_to_all_displays()
    {
        AppSettings settings = SettingsStore.Deserialize("""{ "DisplayTargetMode": "AllDisplays" }""");
        Assert.Equal(DisplayTargetMode.AllDisplays, settings.DisplayTargetMode);
    }

    [Fact]
    public void Selecting_no_displays_falls_back_to_all_displays()
    {
        // "Only the ones I tick" with nothing ticked blanks every display anyway,
        // so the stored mode is corrected to say what will actually happen.
        AppSettings settings = SettingsStore.Deserialize("""
            { "DisplayTargetMode": "SelectedDisplays", "SelectedDisplayIds": [] }
            """);

        Assert.Equal(DisplayTargetMode.AllDisplays, settings.DisplayTargetMode);
    }

    [Fact]
    public void The_schema_version_is_stamped_after_normalizing()
    {
        AppSettings settings = SettingsStore.Deserialize("""{ "SchemaVersion": 0 }""");

        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
    }

    /// <summary>
    /// The first release wrote no SchemaVersion at all. Reading such a file as if it
    /// were the current shape skips the v1 → v2 display migration, and the saved
    /// selection — still GDI slot names — then matches no attached monitor.
    /// </summary>
    [Fact]
    public void A_file_without_a_schema_version_is_read_as_the_first_version()
    {
        AppSettings settings = SettingsStore.Deserialize("""
            { "DisplayTargetMode": "SelectedDisplays", "SelectedDisplayIds": ["\\\\.\\DISPLAY1"] }
            """);

        Assert.Equal(AppSettings.LegacySchemaVersion, settings.LoadedSchemaVersion);
        Assert.True(settings.LoadedSchemaVersion < AppSettings.StableDisplayIdSchemaVersion);
    }

    [Fact]
    public void A_file_written_by_this_build_is_not_migrated_again()
    {
        AppSettings settings = SettingsStore.Deserialize($$"""
            { "SchemaVersion": {{AppSettings.CurrentSchemaVersion}} }
            """);

        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.LoadedSchemaVersion);
    }

    /// <summary>
    /// The flip side of defaulting the version to v1: a fresh install has nothing to
    /// migrate, and the file it writes has to say so rather than claiming to be older
    /// than it is.
    /// </summary>
    [Fact]
    public void A_fresh_install_is_written_with_the_current_schema_version()
    {
        Directory.CreateDirectory(_folder);
        var store = new SettingsStore(_folder);

        AppSettings settings = store.Load();
        store.EnsureSaved(settings);

        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(
            AppSettings.CurrentSchemaVersion,
            SettingsStore.Deserialize(File.ReadAllText(store.SettingsFilePath)).LoadedSchemaVersion);
    }

    [Fact]
    public void Orphaned_temp_files_are_swept_on_load()
    {
        Directory.CreateDirectory(_folder);
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings());

        // What a crash between the write and the replace leaves behind.
        File.WriteAllText(store.SettingsFilePath + ".deadbeef.tmp", "{}");
        File.WriteAllText(store.SettingsFilePath + ".deadbeef.tmp.bak", "{}");

        store.Load();

        Assert.Equal(new[] { store.SettingsFilePath }, Directory.GetFiles(_folder));
    }

    [Fact]
    public void Dismiss_triggers_reflect_the_three_switches()
    {
        var settings = new AppSettings
        {
            DismissOnKeyPress = true,
            DismissOnMouseMove = false,
            DismissOnMouseClick = true
        };

        Assert.Equal(DismissTriggers.KeyPress | DismissTriggers.MouseClick, settings.GetDismissTriggers());

        settings.DismissOnKeyPress = false;
        settings.DismissOnMouseClick = false;

        Assert.Equal(DismissTriggers.None, settings.GetDismissTriggers());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail the test run.
        }
    }
}
