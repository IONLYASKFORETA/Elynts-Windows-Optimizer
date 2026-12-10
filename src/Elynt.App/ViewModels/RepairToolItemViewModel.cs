using System.Collections.ObjectModel;
using Elynt.Core.Repair;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>
/// One repair tool: its description, restart need and run time up front, then live progress, the summary and the log,
/// and on its row how the run is going or went.
/// </summary>
/// <param name="jobs">The window's long jobs, which show a run as a dot on Repair and on the taskbar button.</param>
public sealed class RepairToolItemViewModel(RepairToolView view, LongJobs? jobs = null) : ObservableObject
{
    private const int MaxOutputLines = 200;

    private bool _isRunning;
    private double? _percent;
    private string? _stepText;
    private (int Step, int Count)? _step;
    private RepairResult? _result;
    private readonly LongJob? _job = jobs?.For(Sections.Repair);

    public RepairToolView View { get; } = view;

    public string Name => View.Name;

    public string RestartBadge => View.Restart switch
    {
        RestartNeed.None => "No restart",
        RestartNeed.Maybe => "May need a restart",
        _ => "Needs a restart",
    };

    public bool IsOptIn => View.Confirmation is not null;

    /// <summary>How long the tool usually takes ("10–30 min"), or null when the service doesn't say.</summary>
    public string? RunTime => View.RunTime;

    public bool HasRunTime => RunTime is not null;

    /// <summary>
    /// The run on the tool's row: "Running… step 2 of 3" while it runs, then "Done" or "Failed" until it runs again;
    /// null before it has run.
    /// </summary>
    public string? RowStatus =>
        IsRunning ? _step is var (step, count) ? $"Running… step {step} of {count}" : "Running…"
        : Result is { } result ? result.Succeeded ? "Done" : "Failed"
        : null;

    /// <summary>The last run failed, so its row's status shows as a warning.</summary>
    public bool HasFailed => !IsRunning && Result is { Succeeded: false };

    /// <summary>The latest output lines, newest last.</summary>
    public ObservableCollection<string> Output { get; } = [];

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (Set(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(CanRun));
                OnStatusChanged();
            }
        }
    }

    public bool CanRun => View.Available && !IsRunning;

    public string? StepText
    {
        get => _stepText;
        private set => Set(ref _stepText, value);
    }

    public double Percent => _percent ?? 0;

    public bool IsIndeterminate => IsRunning && _percent is null;

    public RepairResult? Result
    {
        get => _result;
        set
        {
            if (Set(ref _result, value))
            {
                OnPropertyChanged(nameof(HasResult));
                OnPropertyChanged(nameof(HasLog));
                OnPropertyChanged(nameof(HasFollowUp));
                OnStatusChanged();
            }
        }
    }

    public bool HasResult => Result is not null;

    public bool HasLog => !string.IsNullOrEmpty(Result?.LogText);

    public bool HasFollowUp => Result?.FollowUpToolId is not null;

    public void Start()
    {
        Output.Clear();
        Result = null;
        _percent = null;
        _step = null;
        StepText = "Starting…";
        IsRunning = true;
        OnProgressChanged();
        _job?.Start($"{Name}: starting…");
    }

    /// <summary>A step has started, or a step wrote a line. Ignored once the run has finished.</summary>
    public void Report(RepairProgress progress)
    {
        if (!IsRunning)
            return;
        if (progress.Line is null)
        {
            _percent = null;
            _step = (progress.Step, progress.StepCount);
            StepText = LongJob.StepText(progress.Step, progress.StepCount, progress.StepName);
            OnStatusChanged();
        }
        else
        {
            if (progress.Percent is { } percent)
                _percent = percent;
            Output.Add(progress.Line);
            while (Output.Count > MaxOutputLines)
                Output.RemoveAt(0);
        }
        OnProgressChanged();
        // The taskbar button covers the whole run: the steps done, and how far the one under way has got.
        _job?.Report(
            _percent is { } stepPercent ? (progress.Step - 1 + stepPercent / 100) / progress.StepCount : null,
            $"{Name}: step {progress.Step} of {progress.StepCount}");
    }

    public void Finish(RepairResult result)
    {
        Result = result;
        IsRunning = false;
        StepText = null;
        OnProgressChanged();
        _job?.End(result.Succeeded);
    }

    private void OnStatusChanged()
    {
        OnPropertyChanged(nameof(RowStatus));
        OnPropertyChanged(nameof(HasFailed));
    }

    private void OnProgressChanged()
    {
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(IsIndeterminate));
    }
}
