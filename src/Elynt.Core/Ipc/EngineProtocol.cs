using System.Text.Json;
using System.Text.Json.Serialization;
using Elynt.Core.Apps;
using Elynt.Core.Bios;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Services;
using Elynt.Core.Tweaks;
using Elynt.Core.Startup;
using Elynt.Core.Cleanup;
using Elynt.Core.UpdateControl;
using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Profiles;
using Elynt.Core.LowLevel;
using Elynt.Core.Repair;
using Elynt.Core.Sensors;
using Elynt.Core.Tuning;
using Elynt.Core.Tuning.Cpu;
using Elynt.Core.Drift;
using Elynt.Core.Overview;
using Elynt.Core.Search;
using Elynt.Core.Measuring;

namespace Elynt.Core.Ipc;

/// <summary>One request per <see cref="IEngine"/> command.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "command")]
[JsonDerivedType(typeof(ListTweaksRequest), "listTweaks")]
[JsonDerivedType(typeof(ApplyRequest), "apply")]
// "revert" is the name earlier builds send, kept so a window and a service from different builds still talk mid-update.
[JsonDerivedType(typeof(UndoTweakRequest), "revert")]
[JsonDerivedType(typeof(ListHistoryRequest), "listHistory")]
[JsonDerivedType(typeof(UndoChangeRequest), "undoChange")]
[JsonDerivedType(typeof(RestoreEverythingRequest), "restoreEverything")]
[JsonDerivedType(typeof(ListAppsRequest), "listApps")]
[JsonDerivedType(typeof(InstallAppsRequest), "installApps")]
[JsonDerivedType(typeof(SearchAppsRequest), "searchApps")]
[JsonDerivedType(typeof(ListInstalledAppsRequest), "listInstalledApps")]
[JsonDerivedType(typeof(UpdateAppsRequest), "updateApps")]
[JsonDerivedType(typeof(UpdateAllAppsRequest), "updateAllApps")]
[JsonDerivedType(typeof(UninstallAppsRequest), "uninstallApps")]
[JsonDerivedType(typeof(ListRepairToolsRequest), "listRepairTools")]
[JsonDerivedType(typeof(RunRepairRequest), "runRepair")]
[JsonDerivedType(typeof(GetBiosReportRequest), "getBiosReport")]
[JsonDerivedType(typeof(ListServicesRequest), "listServices")]
[JsonDerivedType(typeof(SetServiceStartRequest), "setServiceStart")]
[JsonDerivedType(typeof(UndoServiceChangeRequest), "undoServiceChange")]
[JsonDerivedType(typeof(ListStartupItemsRequest), "listStartupItems")]
[JsonDerivedType(typeof(SetStartupItemEnabledRequest), "setStartupItemEnabled")]
[JsonDerivedType(typeof(DeleteStartupItemRequest), "deleteStartupItem")]
[JsonDerivedType(typeof(CheckNewStartupItemsRequest), "checkNewStartupItems")]
[JsonDerivedType(typeof(ScanCleanupRequest), "scanCleanup")]
[JsonDerivedType(typeof(CleanRequest), "clean")]
[JsonDerivedType(typeof(GetCleanupScheduleRequest), "getCleanupSchedule")]
[JsonDerivedType(typeof(SetWeeklyCleanupRequest), "setWeeklyCleanup")]
[JsonDerivedType(typeof(StartWindowsUpdateRequest), "startWindowsUpdate")]
[JsonDerivedType(typeof(GetWindowsUpdateStatusRequest), "getWindowsUpdateStatus")]
[JsonDerivedType(typeof(GetDriversRequest), "getDrivers")]
[JsonDerivedType(typeof(CheckDriverRequest), "checkDriver")]
[JsonDerivedType(typeof(InstallDriverRequest), "installDriver")]
[JsonDerivedType(typeof(GetDriverCleaningRequest), "getDriverCleaning")]
[JsonDerivedType(typeof(CleanDriversRequest), "cleanDrivers")]
[JsonDerivedType(typeof(RestoreDriversRequest), "restoreDrivers")]
[JsonDerivedType(typeof(ListGamesRequest), "listGames")]
[JsonDerivedType(typeof(AddGameRequest), "addGame")]
[JsonDerivedType(typeof(RemoveGameRequest), "removeGame")]
[JsonDerivedType(typeof(GetGpuTuningRequest), "getGpuTuning")]
[JsonDerivedType(typeof(SetGpuTuningRequest), "setGpuTuning")]
[JsonDerivedType(typeof(AutoTuneGpuRequest), "autoTuneGpu")]
[JsonDerivedType(typeof(ConfirmGpuTuningRequest), "confirmGpuTuning")]
[JsonDerivedType(typeof(RevertGpuTuningRequest), "revertGpuTuning")]
[JsonDerivedType(typeof(ResetGpuTuningRequest), "resetGpuTuning")]
[JsonDerivedType(typeof(CheckDriftRequest), "checkDrift")]
[JsonDerivedType(typeof(ReapplyDriftRequest), "reapplyDrift")]
[JsonDerivedType(typeof(GetDriftSettingsRequest), "getDriftSettings")]
[JsonDerivedType(typeof(SetAutoReapplyRequest), "setAutoReapply")]
[JsonDerivedType(typeof(DriverSettingsChangesRequest), "driverSettingsChanges")]
[JsonDerivedType(typeof(ListProfilesRequest), "listProfiles")]
[JsonDerivedType(typeof(SaveProfileRequest), "saveProfile")]
[JsonDerivedType(typeof(CheckProfileRequest), "checkProfile")]
[JsonDerivedType(typeof(DeleteProfileRequest), "deleteProfile")]
[JsonDerivedType(typeof(TakeProfileNotesRequest), "takeProfileNotes")]
[JsonDerivedType(typeof(ProfileCoreChoiceRequest), "profileCoreChoice")]
[JsonDerivedType(typeof(StartOnOffTestRequest), "startOnOffTest")]
[JsonDerivedType(typeof(StopOnOffTestRequest), "stopOnOffTest")]
[JsonDerivedType(typeof(ListOnOffTestsRequest), "listOnOffTests")]
[JsonDerivedType(typeof(AcceptGpuWarningRequest), "acceptGpuWarning")]
[JsonDerivedType(typeof(GetPawnIoRequest), "getPawnIo")]
[JsonDerivedType(typeof(InstallPawnIoRequest), "installPawnIo")]
[JsonDerivedType(typeof(UninstallPawnIoRequest), "uninstallPawnIo")]
[JsonDerivedType(typeof(GetSensorsRequest), "getSensors")]
[JsonDerivedType(typeof(GetCpuTuningRequest), "getCpuTuning")]
[JsonDerivedType(typeof(SetCpuTuningRequest), "setCpuTuning")]
[JsonDerivedType(typeof(ConfirmCpuTuningRequest), "confirmCpuTuning")]
[JsonDerivedType(typeof(RevertCpuTuningRequest), "revertCpuTuning")]
[JsonDerivedType(typeof(ResetCpuTuningRequest), "resetCpuTuning")]
[JsonDerivedType(typeof(RunCpuStressTestRequest), "runCpuStressTest")]
[JsonDerivedType(typeof(SetCpuAutoApplyRequest), "setCpuAutoApply")]
[JsonDerivedType(typeof(GetPcOverviewRequest), "getPcOverview")]
[JsonDerivedType(typeof(ChooseRequest), "choose")]
[JsonDerivedType(typeof(SearchRequest), "search")]
[JsonDerivedType(typeof(ListAdviceRequest), "listAdvice")]
[JsonDerivedType(typeof(ListResultsRequest), "listResults")]
[JsonDerivedType(typeof(GetGameReportRequest), "getGameReport")]
[JsonDerivedType(typeof(ListResultsByChangeRequest), "listResultsByChange")]
[JsonDerivedType(typeof(GetThisPcReportRequest), "getThisPcReport")]
[JsonDerivedType(typeof(SetMeasuringRequest), "setMeasuring")]
[JsonDerivedType(typeof(ClearSessionsRequest), "clearSessions")]
[JsonDerivedType(typeof(WatchLiveRequest), "watchLive")]
[JsonDerivedType(typeof(ListSpotTestChangesRequest), "listSpotTestChanges")]
[JsonDerivedType(typeof(StartSpotTestRequest), "startSpotTest")]
[JsonDerivedType(typeof(RunSpotTestRequest), "runSpotTest")]
[JsonDerivedType(typeof(RunSpotTestAgainRequest), "runSpotTestAgain")]
[JsonDerivedType(typeof(EndSpotTestRequest), "endSpotTest")]
[JsonDerivedType(typeof(ListChecksRequest), "listChecks")]
[JsonDerivedType(typeof(DismissCheckRequest), "dismissCheck")]
[JsonDerivedType(typeof(ShowCheckAgainRequest), "showCheckAgain")]
[JsonDerivedType(typeof(RunConnectionTestRequest), "runConnectionTest")]
[JsonDerivedType(typeof(RunBufferbloatTestRequest), "runBufferbloatTest")]
[JsonDerivedType(typeof(RunDriverLatencyTestRequest), "runDriverLatencyTest")]
[JsonDerivedType(typeof(SaveMousePollingRequest), "saveMousePolling")]
public abstract record EngineRequest;

public sealed record ListTweaksRequest : EngineRequest;

public sealed record ApplyRequest(string TweakId, ApplyOptions? Options = null) : EngineRequest;

public sealed record UndoTweakRequest(string TweakId) : EngineRequest;

public sealed record ListHistoryRequest : EngineRequest;

public sealed record UndoChangeRequest(Guid ChangeId) : EngineRequest;

public sealed record RestoreEverythingRequest : EngineRequest;

public sealed record ListAppsRequest : EngineRequest;

/// <summary>Streams an <see cref="InstallProgressEvent"/> per step of the queue, then the report.</summary>
public sealed record InstallAppsRequest(IReadOnlyList<string> AppIds, bool AllRuntimes, bool AllowNotReviewed = false) : EngineRequest;

public sealed record SearchAppsRequest(string Query) : EngineRequest;

public sealed record ListInstalledAppsRequest : EngineRequest;

/// <summary>Streams an <see cref="InstallProgressEvent"/> per step, like an install.</summary>
public sealed record UpdateAppsRequest(IReadOnlyList<string> AppIds) : EngineRequest;

/// <summary>Streams an <see cref="InstallProgressEvent"/> per step, like an install.</summary>
public sealed record UpdateAllAppsRequest : EngineRequest;

/// <summary>Streams an <see cref="InstallProgressEvent"/> per step, like an install.</summary>
/// <param name="Confirmed">The user confirmed the removal. The Engine refuses it otherwise.</param>
public sealed record UninstallAppsRequest(IReadOnlyList<string> AppIds, bool Confirmed = false) : EngineRequest;

public sealed record ListRepairToolsRequest : EngineRequest;

/// <summary>Long-running: streams a <see cref="RepairProgressEvent"/> per step and output line, then the result.</summary>
public sealed record RunRepairRequest(string ToolId, bool Confirmed) : EngineRequest;

public sealed record GetBiosReportRequest : EngineRequest;

public sealed record ListServicesRequest : EngineRequest;

public sealed record SetServiceStartRequest(string ServiceName, ServiceStart Start, ApplyOptions? Options = null) : EngineRequest;

public sealed record UndoServiceChangeRequest(string ServiceName) : EngineRequest;

/// <summary>Long-running: streams a <see cref="CleanupProgressEvent"/> per category measured, then the scan.</summary>
public sealed record ScanCleanupRequest : EngineRequest;

/// <summary>Long-running: streams a <see cref="CleanupProgressEvent"/> per category cleaned, then the report.</summary>
public sealed record CleanRequest(IReadOnlyList<string> CategoryIds, bool ConfirmDestructive) : EngineRequest;

public sealed record GetCleanupScheduleRequest : EngineRequest;

public sealed record SetWeeklyCleanupRequest(bool Enabled) : EngineRequest;
public sealed record StartWindowsUpdateRequest : EngineRequest;

public sealed record GetWindowsUpdateStatusRequest : EngineRequest;

public sealed record GetDriversRequest : EngineRequest;

public sealed record CheckDriverRequest(DriverRequest Request) : EngineRequest;

/// <summary>Long-running: streams a <see cref="DriverInstallProgressEvent"/> per step, then the result.</summary>
public sealed record InstallDriverRequest(DriverRequest Request) : EngineRequest;

public sealed record GetDriverCleaningRequest : EngineRequest;

/// <summary>Long-running: exports, then deletes; DDU also downloads and runs a third-party tool.</summary>
public sealed record CleanDriversRequest(DriverCleanRequest Request) : EngineRequest;

/// <summary>Long-running: reinstalls the exported drivers.</summary>
public sealed record RestoreDriversRequest(string BackupId) : EngineRequest;

public sealed record ListGamesRequest : EngineRequest;

public sealed record AddGameRequest(string ExePath) : EngineRequest;

public sealed record RemoveGameRequest(string ExePath) : EngineRequest;

public sealed record GetGpuTuningRequest : EngineRequest;

public sealed record SetGpuTuningRequest(string DeviceId, IReadOnlyDictionary<string, int> Values) : EngineRequest;

public sealed record AutoTuneGpuRequest(string DeviceId, AutoTuneKind Kind) : EngineRequest;

public sealed record ConfirmGpuTuningRequest(string DeviceId) : EngineRequest;

public sealed record RevertGpuTuningRequest(string DeviceId) : EngineRequest;

public sealed record ResetGpuTuningRequest(string DeviceId) : EngineRequest;

public sealed record AcceptGpuWarningRequest(string DeviceId) : EngineRequest;

public sealed record GetPawnIoRequest : EngineRequest;

/// <summary>Long-running: downloads and runs PawnIO's setup.</summary>
public sealed record InstallPawnIoRequest(bool AcceptFaceitWarning) : EngineRequest;

/// <summary>Long-running: runs PawnIO's uninstaller.</summary>
public sealed record UninstallPawnIoRequest : EngineRequest;

public sealed record GetSensorsRequest : EngineRequest;

public sealed record GetCpuTuningRequest(bool Advanced) : EngineRequest;

public sealed record SetCpuTuningRequest(CpuTune Tune, CpuTuningOptions Options) : EngineRequest;

public sealed record ConfirmCpuTuningRequest : EngineRequest;

public sealed record RevertCpuTuningRequest : EngineRequest;

public sealed record ResetCpuTuningRequest : EngineRequest;

/// <summary>Long-running: the stress test takes minutes.</summary>
public sealed record RunCpuStressTestRequest : EngineRequest;

public sealed record SetCpuAutoApplyRequest(bool On) : EngineRequest;

/// <summary>
/// Something a running command reports before its reply. Every command that streams progress uses this one
/// stream; each kind of event is one derived record.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "event")]
[JsonDerivedType(typeof(InstallProgressEvent), "installProgress")]
[JsonDerivedType(typeof(RepairProgressEvent), "repairProgress")]
[JsonDerivedType(typeof(CleanupProgressEvent), "cleanupProgress")]
[JsonDerivedType(typeof(DriverInstallProgressEvent), "driverInstallProgress")]
[JsonDerivedType(typeof(LiveReadoutEvent), "liveReadout")]
[JsonDerivedType(typeof(TestProgressEvent), "testProgress")]
[JsonDerivedType(typeof(SpotRunEvent), "spotRun")]
public abstract record EngineEvent;

public sealed record InstallProgressEvent(InstallProgress Progress) : EngineEvent;

public sealed record RepairProgressEvent(RepairProgress Progress) : EngineEvent;

public sealed record CleanupProgressEvent(CleanupProgress Progress) : EngineEvent;
public sealed record DriverInstallProgressEvent(DriverInstallProgress Progress) : EngineEvent;

/// <summary>A running game's newest live readout, streamed while the window watches it (<see cref="WatchLiveRequest"/>).</summary>
public sealed record LiveReadoutEvent(LiveReadout Readout) : EngineEvent;

/// <summary>How far a test the user started from PC checks has got. Every such test streams this one event.</summary>
public sealed record TestProgressEvent(TestProgress Progress) : EngineEvent;

/// <summary>A spot test run starting or ending, for the window's sounds (<see cref="RunSpotTestRequest"/>).</summary>
public sealed record SpotRunEvent(SpotRunProgress Progress) : EngineEvent;

/// <summary>
/// One line from the service. <see cref="Error"/> is set only when the service itself failed. A line carrying
/// <see cref="Event"/> is streamed while the command runs; any number of them come before the reply proper.
/// <see cref="Refused"/> is the whole reply to every request from an account that isn't an administrator account.
/// </summary>
public sealed record EngineResponse(
    IReadOnlyList<TweakView>? Tweaks = null,
    CommandResult? Result = null,
    string? Error = null,
    IReadOnlyList<ChangeView>? History = null,
    RestoreResult? Restore = null,
    BiosReport? Bios = null,
    IReadOnlyList<AppView>? Apps = null,
    InstallReport? Install = null,
    AppSearchReport? AppSearch = null,
    InstalledAppsReport? InstalledApps = null,
    IReadOnlyList<RepairToolView>? RepairTools = null,
    RepairResult? RepairResult = null,
    DriverReport? Drivers = null,
    DriverCheck? DriverCheck = null,
    DriverInstallResult? DriverInstall = null,
    DriverCleaningReport? DriverCleaning = null,
    DriverCleanResult? DriverClean = null,
    IReadOnlyList<InstalledGame>? Games = null,
    GameCommandResult? GameResult = null,
    GpuTuningReport? GpuTuning = null,
    TuningResult? Tuning = null,
    UpdateRunStatus? WindowsUpdate = null,
    EngineEvent? Event = null,
    PawnIoReport? PawnIo = null,
    PawnIoResult? PawnIoResult = null,
    SensorReport? Sensors = null,
    IReadOnlyList<ServiceView>? Services = null,
    ServiceResult? ServiceResult = null,
    IReadOnlyList<StartupItemView>? StartupItems = null,
    StartupCommandResult? StartupResult = null,
    CleanupScan? CleanupScan = null,
    CleanupReport? CleanupReport = null,
    CleanupSchedule? CleanupSchedule = null,
    DriftReport? Drift = null,
    ReapplyResult? Reapply = null,
    DriftSettings? DriftSettings = null,
    long? DriverSettingsChanges = null,
    IReadOnlyList<GameProfile>? Profiles = null,
    ProfileResult? ProfileResult = null,
    IReadOnlyList<ProfileNote>? ProfileNotes = null,
    IReadOnlyList<OnOffTestView>? OnOffTests = null,
    CpuTuningReport? CpuTuning = null,
    CpuTuningResult? CpuResult = null,
    PcOverview? Overview = null,
    string? Refused = null,
    ChoiceResult? Choice = null,
    IReadOnlyList<SearchResult>? SearchResults = null,
    IReadOnlyList<AdviceView>? Advice = null,
    ResultsList? Results = null,
    GameReport? GameReport = null,
    IReadOnlyList<ChangeResult>? ResultsByChange = null,
    ThisPcReport? ThisPc = null,
    MeasuringResult? Measuring = null,
    PcChecksReport? Checks = null,
    CheckCommandResult? CheckResult = null,
    ConnectionTestResult? ConnectionTest = null,
    BufferbloatResult? BufferbloatTest = null,
    DriverLatencyResult? DriverLatencyTest = null,
    MousePollingResult? MousePolling = null,
    Profiles.CoreChoice? CoreChoice = null,
    SpotTestResult? SpotTest = null,
    IReadOnlyList<SpotTestChange>? SpotTestChanges = null)
{
    [JsonIgnore]
    public bool IsEvent => Event is not null;
}

/// <summary>
/// Newline-delimited JSON over a named pipe: one request line, then any number of event lines, then one response line.
/// </summary>
public static class EngineProtocol
{
    public const string PipeName = "Elynt.Optimizer.Engine";

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T message) => JsonSerializer.Serialize(message, Options);

    public static T Deserialize<T>(string line) =>
        JsonSerializer.Deserialize<T>(line, Options) ?? throw new JsonException("Empty message.");

    /// <param name="sendEvent">Receives the command's events, in order, on the thread running the command.</param>
    public static async Task<EngineResponse> DispatchAsync(
        IEngine engine,
        EngineRequest request,
        Action<EngineEvent>? sendEvent = null,
        CancellationToken cancellation = default) => request switch
    {
        ListTweaksRequest => new(Tweaks: engine.ListTweaks()),
        ApplyRequest apply => new(Result: engine.Apply(apply.TweakId, apply.Options)),
        UndoTweakRequest undo => new(Result: engine.UndoTweak(undo.TweakId)),
        ListHistoryRequest => new(History: engine.ListHistory()),
        UndoChangeRequest undo => new(Result: engine.UndoChange(undo.ChangeId)),
        RestoreEverythingRequest => new(Restore: engine.RestoreEverything()),
        ListAppsRequest => new(Apps: engine.ListApps()),
        InstallAppsRequest install => new(Install: engine.InstallApps(
            install.AppIds, install.AllRuntimes, Relay<InstallProgress>(p => new InstallProgressEvent(p), sendEvent), install.AllowNotReviewed)),
        SearchAppsRequest search => new(AppSearch: engine.SearchApps(search.Query)),
        ListInstalledAppsRequest => new(InstalledApps: engine.ListInstalledApps()),
        UpdateAppsRequest update => new(Install: engine.UpdateApps(
            update.AppIds, Relay<InstallProgress>(p => new InstallProgressEvent(p), sendEvent))),
        UpdateAllAppsRequest => new(Install: engine.UpdateAllApps(Relay<InstallProgress>(p => new InstallProgressEvent(p), sendEvent))),
        UninstallAppsRequest uninstall => new(Install: engine.UninstallApps(
            uninstall.AppIds, uninstall.Confirmed, Relay<InstallProgress>(p => new InstallProgressEvent(p), sendEvent))),
        ListRepairToolsRequest => new(RepairTools: engine.ListRepairTools()),
        RunRepairRequest run => new(RepairResult: await engine.RunRepairAsync(
            run.ToolId, run.Confirmed, Relay<RepairProgress>(p => new RepairProgressEvent(p), sendEvent), cancellation)),
        GetBiosReportRequest => new(Bios: engine.GetBiosReport()),
        ListServicesRequest => new(Services: engine.ListServices()),
        SetServiceStartRequest set => new(ServiceResult: engine.SetServiceStart(set.ServiceName, set.Start, set.Options)),
        UndoServiceChangeRequest undo => new(ServiceResult: engine.UndoServiceChange(undo.ServiceName)),
        ListStartupItemsRequest => new(StartupItems: engine.ListStartupItems()),
        SetStartupItemEnabledRequest set => new(StartupResult: engine.SetStartupItemEnabled(set.ItemId, set.Enabled)),
        CheckNewStartupItemsRequest => new(StartupItems: engine.CheckNewStartupItems()),
        DeleteStartupItemRequest delete => new(StartupResult: engine.DeleteStartupItem(delete.ItemId, delete.ConfirmDestructive)),
        ScanCleanupRequest => new(CleanupScan: await engine.ScanCleanupAsync(
            Relay<CleanupProgress>(p => new CleanupProgressEvent(p), sendEvent), cancellation)),
        CleanRequest clean => new(CleanupReport: await engine.CleanAsync(
            clean.CategoryIds, clean.ConfirmDestructive, Relay<CleanupProgress>(p => new CleanupProgressEvent(p), sendEvent), cancellation)),
        GetCleanupScheduleRequest => new(CleanupSchedule: engine.GetCleanupSchedule()),
        SetWeeklyCleanupRequest weekly => new(CleanupSchedule: engine.SetWeeklyCleanup(weekly.Enabled)),
        StartWindowsUpdateRequest => new(WindowsUpdate: engine.StartWindowsUpdate()),
        GetWindowsUpdateStatusRequest => new(WindowsUpdate: engine.GetWindowsUpdateStatus()),
        GetDriversRequest => new(Drivers: engine.GetDrivers()),
        CheckDriverRequest check => new(DriverCheck: engine.CheckDriver(check.Request)),
        InstallDriverRequest install => new(DriverInstall: engine.InstallDriver(
            install.Request, Relay<DriverInstallProgress>(p => new DriverInstallProgressEvent(p), sendEvent))),
        GetDriverCleaningRequest => new(DriverCleaning: engine.GetDriverCleaning()),
        CleanDriversRequest clean => new(DriverClean: engine.CleanDrivers(clean.Request)),
        RestoreDriversRequest restore => new(DriverClean: engine.RestoreDrivers(restore.BackupId)),
        ListGamesRequest => new(Games: engine.ListGames()),
        AddGameRequest add => new(GameResult: engine.AddGame(add.ExePath)),
        RemoveGameRequest remove => new(GameResult: engine.RemoveGame(remove.ExePath)),
        GetGpuTuningRequest => new(GpuTuning: engine.GetGpuTuning()),
        SetGpuTuningRequest set => new(Tuning: engine.SetGpuTuning(set.DeviceId, set.Values)),
        AutoTuneGpuRequest auto => new(Tuning: engine.AutoTuneGpu(auto.DeviceId, auto.Kind)),
        ConfirmGpuTuningRequest confirm => new(Tuning: engine.ConfirmGpuTuning(confirm.DeviceId)),
        RevertGpuTuningRequest revert => new(Tuning: engine.RevertGpuTuning(revert.DeviceId)),
        ResetGpuTuningRequest reset => new(Tuning: engine.ResetGpuTuning(reset.DeviceId)),
        CheckDriftRequest => new(Drift: engine.CheckDrift()),
        ReapplyDriftRequest reapply => new(Reapply: engine.ReapplyDrift(reapply.TweakIds, reapply.ConfirmDestructive)),
        GetDriftSettingsRequest => new(DriftSettings: engine.GetDriftSettings()),
        SetAutoReapplyRequest auto => new(DriftSettings: engine.SetAutoReapply(auto.Enabled)),
        DriverSettingsChangesRequest => new(DriverSettingsChanges: engine.DriverSettingsChanges()),
        ListProfilesRequest => new(Profiles: engine.ListProfiles()),
        SaveProfileRequest save => new(ProfileResult: engine.SaveProfile(save.Profile)),
        CheckProfileRequest check => new(ProfileResult: engine.CheckProfile(check.Profile)),
        ProfileCoreChoiceRequest => new(CoreChoice: engine.ProfileCoreChoice()),
        DeleteProfileRequest delete => new(ProfileResult: engine.DeleteProfile(delete.ExePath)),
        TakeProfileNotesRequest => new(ProfileNotes: engine.TakeProfileNotes()),
        StartOnOffTestRequest start => new(ProfileResult: engine.StartOnOffTest(start.ExePath, start.TweakId)),
        StopOnOffTestRequest stop => new(ProfileResult: engine.StopOnOffTest(stop.ExePath)),
        ListOnOffTestsRequest => new(OnOffTests: engine.ListOnOffTests()),
        AcceptGpuWarningRequest accept => new(Tuning: engine.AcceptGpuWarning(accept.DeviceId)),
        GetPawnIoRequest => new(PawnIo: engine.GetPawnIo()),
        InstallPawnIoRequest install => new(PawnIoResult: engine.InstallPawnIo(install.AcceptFaceitWarning)),
        UninstallPawnIoRequest => new(PawnIoResult: engine.UninstallPawnIo()),
        GetSensorsRequest => new(Sensors: engine.GetSensors()),
        GetCpuTuningRequest get => new(CpuTuning: engine.GetCpuTuning(get.Advanced)),
        SetCpuTuningRequest set => new(CpuResult: engine.SetCpuTuning(set.Tune, set.Options)),
        ConfirmCpuTuningRequest => new(CpuResult: engine.ConfirmCpuTuning()),
        RevertCpuTuningRequest => new(CpuResult: engine.RevertCpuTuning()),
        ResetCpuTuningRequest => new(CpuResult: engine.ResetCpuTuning()),
        RunCpuStressTestRequest => new(CpuResult: engine.RunCpuStressTest(cancellation)),
        SetCpuAutoApplyRequest autoApply => new(CpuResult: engine.SetCpuAutoApply(autoApply.On)),
        GetPcOverviewRequest => new(Overview: engine.GetPcOverview()),
        ChooseRequest choose => new(Choice: engine.Choose(choose.ChoiceId, choose.TweakId, choose.Options)),
        SearchRequest search => new(SearchResults: engine.Search(search.Query)),
        ListAdviceRequest => new(Advice: engine.ListAdvice()),
        ListResultsRequest => new(Results: engine.ListResults()),
        GetGameReportRequest report => new(GameReport: engine.GetGameReport(report.GameId)),
        ListResultsByChangeRequest => new(ResultsByChange: engine.ListResultsByChange()),
        GetThisPcReportRequest => new(ThisPc: engine.GetThisPcReport()),
        SetMeasuringRequest set => new(Measuring: engine.SetMeasuring(set.GameId, set.On)),
        ClearSessionsRequest clear => new(Measuring: engine.ClearSessions(clear.GameId)),
        WatchLiveRequest watch => new(Measuring: await engine.WatchLiveAsync(
            watch.GameId, Relay<LiveReadout>(r => new LiveReadoutEvent(r), sendEvent), cancellation)),
        ListSpotTestChangesRequest list => new(SpotTestChanges: engine.ListSpotTestChanges(list.GameId)),
        StartSpotTestRequest start => new(SpotTest: engine.StartSpotTest(start.GameId, start.TweakId)),
        RunSpotTestRequest => new(SpotTest: await engine.RunSpotTestAsync(
            Relay<SpotRunProgress>(p => new SpotRunEvent(p), sendEvent), cancellation)),
        RunSpotTestAgainRequest again => new(SpotTest: engine.RunSpotTestAgain(again.GameId, again.Run)),
        EndSpotTestRequest => new(SpotTest: engine.EndSpotTest()),
        ListChecksRequest list => new(Checks: engine.ListChecks(list.Desktop)),
        DismissCheckRequest dismiss => new(CheckResult: engine.DismissCheck(dismiss.Key)),
        ShowCheckAgainRequest show => new(CheckResult: engine.ShowCheckAgain(show.Key)),
        RunConnectionTestRequest => new(ConnectionTest: await engine.RunConnectionTestAsync(
            Relay<TestProgress>(p => new TestProgressEvent(p), sendEvent), cancellation)),
        RunBufferbloatTestRequest => new(BufferbloatTest: await engine.RunBufferbloatTestAsync(
            Relay<TestProgress>(p => new TestProgressEvent(p), sendEvent), cancellation)),
        RunDriverLatencyTestRequest => new(DriverLatencyTest: await engine.RunDriverLatencyTestAsync(
            Relay<TestProgress>(p => new TestProgressEvent(p), sendEvent), cancellation)),
        SaveMousePollingRequest save => new(MousePolling: engine.SaveMousePolling(save.Result)),
        _ => new(Error: $"Unknown command {request.GetType().Name}."),
    };

    /// <summary>
    /// Whether the command is a long job: it can run for minutes, so the service runs it in its own lane and the window
    /// sends it over its long-job connection (<see cref="EnginePipeClient"/>), and neither holds up other commands. Each
    /// long job this round adds (the driver latency test, Check my connection, the bufferbloat test, spot test runs)
    /// goes on this list.
    /// </summary>
    public static bool IsLongRunning(EngineRequest request) =>
        request is RunRepairRequest or InstallDriverRequest or ScanCleanupRequest or CleanRequest
            or InstallPawnIoRequest or UninstallPawnIoRequest or CleanDriversRequest or RestoreDriversRequest
            or RunCpuStressTestRequest or RunConnectionTestRequest or RunBufferbloatTestRequest or RunDriverLatencyTestRequest
            or RunSpotTestRequest;

    /// <summary>
    /// Whether the command is a stream: it sends events for as long as something lasts (a game's live readout, until the
    /// game closes) and changes nothing. It runs outside both lanes, so it never waits for a command or holds one up,
    /// the window sends it over a connection of its own, and the service stops it once the window stops listening.
    /// </summary>
    public static bool IsStream(EngineRequest request) => request is WatchLiveRequest;

    /// <summary>Whether nothing else may run alongside the command, not even a long-running one (an app install, update or uninstall queue).</summary>
    public static bool IsExclusive(EngineRequest request) =>
        request is InstallAppsRequest or UpdateAppsRequest or UpdateAllAppsRequest or UninstallAppsRequest;

    private static IProgress<T> Relay<T>(Func<T, EngineEvent> toEvent, Action<EngineEvent>? sendEvent) =>
        new SyncProgress<T>(value => sendEvent?.Invoke(toEvent(value)));

    /// <summary>Passes progress on synchronously, so events keep their order (unlike <see cref="Progress{T}"/>).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
