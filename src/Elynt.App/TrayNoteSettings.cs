using System.IO;
using System.Text.Json;
using Elynt.App.ViewModels;
using Elynt.Core.Tweaks;
using Serilog;

namespace Elynt.App;

/// <summary>
/// One kind of tray note as a switch: what it does and whether it is on. The page the note is about and Settings'
/// NOTIFICATIONS group bind this same switch, so they always agree. Flipping it saves straight away.
/// </summary>
public sealed class TrayNoteSwitch : ObservableObject
{
    private readonly TrayNoteSettings _settings;

    internal TrayNoteSwitch(TrayNoteSettings settings, string key, string text, string page)
    {
        _settings = settings;
        Key = key;
        Text = text;
        Page = page;
    }

    /// <summary>Its name in the saved file.</summary>
    public string Key { get; }

    /// <summary>What it does, in the words its page and Settings both show.</summary>
    public string Text { get; }

    /// <summary>The page that also has the switch, beside what the note is about, as the sidebar names it.</summary>
    public string Page { get; }

    public bool IsOn
    {
        get => _settings.IsOn(Key);
        set
        {
            if (_settings.Turn(Key, value))
                OnPropertyChanged();
        }
    }
}

/// <summary>
/// Which kinds of tray note the user wants. Each kind is on until the user turns it off; saved per user as one
/// true or false per kind, so a kind an earlier version didn't know starts on.
/// </summary>
public sealed class TrayNoteSettings
{
    private static readonly string DefaultFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElyntOptimizer", "tray-notes.json");

    private readonly string _file;
    private readonly Dictionary<string, bool> _saved;
    private readonly List<TrayNoteSwitch> _all = [];

    private TrayNoteSettings(string file, Dictionary<string, bool> saved)
    {
        _file = file;
        _saved = saved;
        // A new tray note adds its switch here, in the order Settings lists them, and a property for the code that
        // shows the note. The key is its name in the file, so it never changes.
        NewStartupItems = Add(nameof(NewStartupItems), "Tell me in the tray when an app adds itself to startup", Sections.StartupAndServices);
        Drift = Add(nameof(Drift), "Show a tray note when an update or another app undoes changes", "Undo history");
        Profiles = Add(nameof(Profiles), "Quiet tray notes when a profile is applied, undone or skipped", "Per-game profiles");
        Verdicts = Add(nameof(Verdicts), "Show a tray note when a game's result arrives or changes", "Results");
        UrgentFindings = Add(nameof(UrgentFindings),
            "Show a tray note after a game when the graphics card is missing a power cable or overheating", "PC checks");
    }

    /// <summary>A note when an app adds itself to startup.</summary>
    public TrayNoteSwitch NewStartupItems { get; }

    /// <summary>A note when something else (usually a Windows update or an app's own update) undid changes the app made.</summary>
    public TrayNoteSwitch Drift { get; }

    /// <summary>Quiet notes when a per-game profile is applied, undone or skipped.</summary>
    public TrayNoteSwitch Profiles { get; }

    /// <summary>A note when a game's verdict arrives or changes, never after every play session. Clicking it opens Results.</summary>
    public TrayNoteSwitch Verdicts { get; }

    /// <summary>
    /// A note once a game closes when a check that runs during a game found something urgent: a missing GPU power cable
    /// or heavy heat throttling. Clicking it opens the finding on PC checks.
    /// </summary>
    public TrayNoteSwitch UrgentFindings { get; }

    /// <summary>Every tray note switch, in the order Settings' NOTIFICATIONS group lists them.</summary>
    public IReadOnlyList<TrayNoteSwitch> All => _all;

    /// <summary>The one copy the tray, the pages and Settings share.</summary>
    public static TrayNoteSettings Current { get; } = Load(DefaultFile);

    /// <summary>The choices saved in this file, or every note on when there is none or it can't be read.</summary>
    public static TrayNoteSettings Load(string file)
    {
        Dictionary<string, bool>? saved = null;
        try
        {
            if (File.Exists(file))
                saved = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(file));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't read the tray note settings; using the defaults");
        }
        return new TrayNoteSettings(file, saved ?? []);
    }

    private TrayNoteSwitch Add(string key, string text, string page)
    {
        var note = new TrayNoteSwitch(this, key, text, page);
        _all.Add(note);
        return note;
    }

    internal bool IsOn(string key) => _saved.GetValueOrDefault(key, true);

    /// <summary>Turns a kind of note on or off and saves it. False when it already was.</summary>
    internal bool Turn(string key, bool on)
    {
        if (IsOn(key) == on)
            return false;
        _saved[key] = on;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_saved));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't save the tray note settings");
        }
        return true;
    }
}
