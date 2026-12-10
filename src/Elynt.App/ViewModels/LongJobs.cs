namespace Elynt.App.ViewModels;

/// <summary>
/// One long job on a page (a repair, a cleanup, a driver or app install): what it is doing now, for its page, and through
/// <see cref="LongJobs"/> for the sidebar's dot and the taskbar button. Started again for each run.
/// </summary>
public sealed class LongJob : ObservableObject
{
    private readonly LongJobs _jobs;
    private bool _isRunning;
    private string? _text;
    private double? _fraction;

    internal LongJob(string page, LongJobs jobs)
    {
        Page = page;
        _jobs = jobs;
    }

    /// <summary>The page the job belongs to, whose sidebar item shows the dot while it runs.</summary>
    public string Page { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (Set(ref _isRunning, value))
                OnPropertyChanged(nameof(IsIndeterminate));
        }
    }

    /// <summary>What the job is doing now, in the user's words.</summary>
    public string? Text
    {
        get => _text;
        private set => Set(ref _text, value);
    }

    /// <summary>The job has been sent to the service.</summary>
    public void Start(string text)
    {
        lock (_jobs.Gate)
        {
            Fraction = null;
            Text = text;
            IsRunning = true;
            _jobs.Changed(this);
        }
    }

    /// <summary>How far the job has got, from 0 to 1; null while the service can't tell.</summary>
    public double? Fraction
    {
        get => _fraction;
        private set
        {
            if (Set(ref _fraction, value))
            {
                OnPropertyChanged(nameof(Value));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }

    /// <summary>The page's bar (Maximum 1): how far the job has got, or empty while the service can't tell.</summary>
    public double Value => Fraction ?? 0;

    /// <summary>The bar keeps moving while the job runs with no percentage, so it still shows the job is alive.</summary>
    public bool IsIndeterminate => IsRunning && Fraction is null;

    /// <summary>
    /// The job has moved on: how far it has got, if the service says, and what it is doing now. Ignored once the job
    /// has ended, since a report the service sent just before the end can arrive after it.
    /// </summary>
    public void Report(double? fraction, string text)
    {
        lock (_jobs.Gate)
        {
            if (!IsRunning)
                return;
            Fraction = fraction is { } known ? Math.Clamp(known, 0, 1) : null;
            Text = text;
            _jobs.Changed(this);
        }
    }

    /// <summary>A job that has no percentage has reached a step: "Step 2 of 4: Checking the download's signature…".</summary>
    public void Step(int step, int count, string name) => Report(null, StepText(step, count, name));

    /// <summary>How a step reads wherever a job has no percentage.</summary>
    public static string StepText(int step, int count, string name) => $"Step {step} of {count}: {name}";

    /// <summary>The job has ended, done or not.</summary>
    public void End(bool succeeded)
    {
        lock (_jobs.Gate)
        {
            if (!IsRunning)
                return;
            IsRunning = false;
            _jobs.Changed(this, failed: !succeeded);
        }
    }
}

/// <summary>
/// Every long job in the window, so the user can leave a job's page without losing track of it: an orange dot on the
/// sidebar item of each page with a job running, and the jobs' progress on the taskbar button.
/// </summary>
public sealed class LongJobs : ObservableObject
{
    // Only the jobs running now: a page's job that never starts again is forgotten.
    private readonly List<LongJob> _jobs = [];
    // The pages whose last job failed while the user wasn't looking at them.
    private readonly HashSet<string> _failed = [];
    private string? _watching;
    private IReadOnlyDictionary<string, string> _running = new Dictionary<string, string>();
    private TaskbarState _taskbarState;
    private double _taskbarValue;

    /// <summary>
    /// Held while a job changes. The window hears every report on its own thread; without one (the tests), a report
    /// can come in on another thread just as its job ends.
    /// </summary>
    internal object Gate { get; } = new();

    /// <summary>A job on a page, to start as often as it runs.</summary>
    public LongJob For(string page) => new(page, this);

    /// <summary>Each page with a job running, and what its job is doing: the sidebar's dots and their tooltips.</summary>
    public IReadOnlyDictionary<string, string> Running
    {
        get => _running;
        private set => Set(ref _running, value);
    }

    /// <summary>What the taskbar button shows: nothing, the jobs' progress, or a moving bar while a job can't tell.</summary>
    public TaskbarState TaskbarState
    {
        get => _taskbarState;
        private set => Set(ref _taskbarState, value);
    }

    /// <summary>How full the taskbar button's bar is, from 0 to 1.</summary>
    public double TaskbarValue
    {
        get => _taskbarValue;
        private set => Set(ref _taskbarValue, value);
    }

    /// <summary>
    /// The page the user is looking at: the selected page while the window is active, else null. Looking at a page
    /// takes note of how its last job ended, so a failure there no longer turns the taskbar button red.
    /// </summary>
    public string? Watching
    {
        get => _watching;
        set
        {
            lock (Gate)
            {
                _watching = value;
                if (value is not null && _failed.Remove(value))
                    Show();
            }
        }
    }

    /// <summary>A job has started, moved on or ended (<paramref name="failed"/> when it ended without doing its work).</summary>
    internal void Changed(LongJob job, bool failed = false)
    {
        _jobs.Remove(job);
        if (job.IsRunning)
            _jobs.Add(job);
        // A failure the user saw happen needs no red button to tell them.
        if (failed && job.Page != Watching)
            _failed.Add(job.Page);
        Show();
    }

    private void Show()
    {
        var running = _jobs.GroupBy(j => j.Page).ToDictionary(g => g.Key, g => string.Join(Environment.NewLine, g.Select(j => j.Text)));
        // Each sidebar item reads this again when it changes, so a new percentage alone leaves it be.
        if (running.Count != Running.Count || running.Any(r => !Running.TryGetValue(r.Key, out var text) || text != r.Value))
            Running = running;
        // A job still running keeps the button on its progress; a failure nobody has seen shows once none is running.
        (TaskbarState, TaskbarValue) = _jobs switch
        {
            [] when _failed.Count > 0 => (TaskbarState.Error, 1.0),
            [] => (TaskbarState.None, 0.0),
            _ when _jobs.Any(j => j.Fraction is null) => (TaskbarState.Indeterminate, 0.0),
            _ => (TaskbarState.Normal, _jobs.Average(j => j.Fraction!.Value)),
        };
    }
}

/// <summary>What the taskbar button shows, named as Windows names it (WPF's TaskbarItemProgressState).</summary>
public enum TaskbarState
{
    None,
    Indeterminate,
    Normal,
    Error,
}
