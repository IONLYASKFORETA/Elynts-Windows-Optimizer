using System.Security.AccessControl;
using System.Security.Principal;

namespace Elynt.Service;

/// <summary>Where the service keeps its journal and logs: %ProgramData%\ElyntOptimizer.</summary>
internal static class ServicePaths
{
    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ElyntOptimizer");

    public static string Journal { get; } = Path.Combine(Root, "journal", "journal.json");

    /// <summary>Each user's weekly cleaning choice and when it last ran.</summary>
    public static string CleanupSchedule { get; } = Path.Combine(Root, "cleanup-schedule.json");

    /// <summary>Each user's drift state: the Windows build last checked, automatic re-apply, and changes not supported on this build.</summary>
    public static string Drift { get; } = Path.Combine(Root, "drift.json");

    /// <summary>Crash-safe GPU and CPU tuning state: what is tuned, what was confirmed, and whether the last stop was clean.</summary>
    public static string Tuning { get; } = Path.Combine(Root, "tuning", "tuning.json");

    /// <summary>The kept CPU tune, its stress-test pass, auto-apply and crash strikes.</summary>
    public static string CpuProfile { get; } = Path.Combine(Root, "tuning", "cpu.json");

    public static string Logs { get; } = Path.Combine(Root, "logs");

    /// <summary>The startup items each user has already been told about, so only new ones raise a tray note.</summary>
    public static string KnownStartupItems { get; } = Path.Combine(Root, "startup", "known.json");

    /// <summary>Whole-store backups (BCD, firewall, power plans, tasks, drivers, hosts) taken before the first change of each kind.</summary>
    public static string Backups { get; } = Path.Combine(Root, "backups");

    /// <summary>One log per repair run, readable by users so the app can copy them.</summary>
    public static string RepairLogs { get; } = Path.Combine(Logs, "repair");

    /// <summary>Driver installers, between download and install. Users can't write here, so a verified file can't be swapped.</summary>
    public static string Downloads { get; } = Path.Combine(Root, "downloads");

    /// <summary>PawnIO's setup between download and install, and its modules. Users can't write here, so a verified file can't be swapped.</summary>
    public static string PawnIo { get; } = Path.Combine(Root, "pawnio");

    /// <summary>Display drivers exported by pnputil before a clean, one folder per clean, so it can be restored.</summary>
    public static string DriverBackups { get; } = Path.Combine(Backups, "drivers-cleaned");

    /// <summary>DDU, downloaded and installed here only when the user opts in to a deep clean.</summary>
    public static string Ddu { get; } = Path.Combine(Root, "tools", "ddu");

    /// <summary>Games each user added by hand, one file per user SID.</summary>
    public static string Games { get; } = Path.Combine(Root, "games");

    /// <summary>Per-game profiles, one file per user SID.</summary>
    public static string Profiles { get; } = Path.Combine(Root, "profiles");

    /// <summary>PC check findings marked as on purpose, with the reading each was marked on. Whole-PC, like the findings.</summary>
    public static string Checks { get; } = Path.Combine(Root, "checks.json");

    /// <summary>
    /// What the checks that run during a game found in the last game played on this PC. Whole-PC, like the findings.
    /// </summary>
    public static string PlayChecks { get; } = Path.Combine(Root, "play-checks.json");

    /// <summary>The last result of each test the user starts on PC checks. Whole-PC, like the findings.</summary>
    public static string CheckTests { get; } = Path.Combine(Root, "check-tests.json");

    /// <summary>Play sessions, one folder per user SID: every session's numbers, and frame times for each game's last 10.</summary>
    public static string Sessions { get; } = Path.Combine(Root, "sessions");

    /// <summary>
    /// This PC's readings: each start of Windows and the background load after each sign-in. Whole-PC, like the findings.
    /// </summary>
    public static string ThisPc { get; } = Path.Combine(Root, "this-pc.json");

    /// <summary>The PresentMon copy the service runs, checked against its pinned hash. Users can't write here, so it can't be swapped.</summary>
    public static string PresentMon { get; } = Path.Combine(Root, "tools", "presentmon");

    /// <summary>Where the service's own files carry PresentMon, beside its .exe.</summary>
    public static string BundledPresentMon { get; } = Path.Combine(AppContext.BaseDirectory, "tools", "presentmon");

    /// <summary>
    /// Creates the folders. Only SYSTEM and Administrators may write the journal; users may read it and the logs
    /// (so the app can offer "copy log"), but cannot plant or edit files there.
    /// </summary>
    public static void EnsureCreated()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

        var root = new DirectoryInfo(Root);
        if (!root.Exists)
            root.Create(security);
        else
            root.SetAccessControl(security);

        Directory.CreateDirectory(Path.GetDirectoryName(Journal)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Tuning)!);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Backups);
        Directory.CreateDirectory(Path.GetDirectoryName(KnownStartupItems)!);
        Directory.CreateDirectory(RepairLogs);
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Games);
        Directory.CreateDirectory(Profiles);
        Directory.CreateDirectory(PawnIo);
        Directory.CreateDirectory(DriverBackups);
        Directory.CreateDirectory(Ddu);
        Directory.CreateDirectory(Sessions);
        Directory.CreateDirectory(PresentMon);
    }
}
