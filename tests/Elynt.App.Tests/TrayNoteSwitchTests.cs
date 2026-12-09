using System.ComponentModel;
using System.IO;

namespace Elynt.App.Tests;

/// <summary>
/// The tray note switches: each stays on the page it is about, and Settings' NOTIFICATIONS group lists them all. Both
/// places flip the same switch, so they always agree, and the choice is saved for the next launch.
/// </summary>
public sealed class TrayNoteSwitchTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"elynt-tray-notes-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void Settings_lists_every_tray_note_switch_with_the_page_that_also_has_it()
    {
        var settings = TrayNoteSettings.Load(_file);

        Assert.Equal(
            [
                ("Tell me in the tray when an app adds itself to startup", "Startup & Services"),
                ("Show a tray note when an update or another app undoes changes", "Undo history"),
                ("Quiet tray notes when a profile is applied, undone or skipped", "Per-game profiles"),
                ("Show a tray note when a game's result arrives or changes", "Results"),
                ("Show a tray note after a game when the graphics card is missing a power cable or overheating", "PC checks"),
            ],
            settings.All.Select(s => (s.Text, s.Page)));
        Assert.Equal([settings.NewStartupItems, settings.Drift, settings.Profiles, settings.Verdicts, settings.UrgentFindings], settings.All);
    }

    [Fact]
    public void Every_tray_note_is_on_until_the_user_turns_it_off()
    {
        Assert.All(TrayNoteSettings.Load(_file).All, s => Assert.True(s.IsOn));
    }

    [Fact]
    public void Turning_a_note_off_in_Settings_moves_the_switch_on_its_own_page_and_is_remembered_next_launch()
    {
        var settings = TrayNoteSettings.Load(_file);
        var onUndoHistory = settings.Drift;
        var moved = new List<string?>();
        ((INotifyPropertyChanged)onUndoHistory).PropertyChanged += (_, e) => moved.Add(e.PropertyName);

        settings.All.Single(s => s.Page == "Undo history").IsOn = false;

        Assert.False(onUndoHistory.IsOn);
        Assert.Equal([nameof(TrayNoteSwitch.IsOn)], moved);
        Assert.False(TrayNoteSettings.Load(_file).Drift.IsOn);
        Assert.True(TrayNoteSettings.Load(_file).Profiles.IsOn);
    }

    [Fact]
    public void Choices_an_earlier_version_saved_are_kept_and_a_note_it_did_not_know_starts_on()
    {
        File.WriteAllText(_file, """{"NewStartupItems":false,"Drift":true}""");

        var settings = TrayNoteSettings.Load(_file);

        Assert.False(settings.NewStartupItems.IsOn);
        Assert.True(settings.Drift.IsOn);
        Assert.True(settings.Profiles.IsOn);
        Assert.True(settings.Verdicts.IsOn);
    }

    [Fact]
    public void A_file_that_cannot_be_read_leaves_every_note_on()
    {
        File.WriteAllText(_file, "not json");

        Assert.All(TrayNoteSettings.Load(_file).All, s => Assert.True(s.IsOn));
    }
}
