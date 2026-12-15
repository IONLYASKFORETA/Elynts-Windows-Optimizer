using System.Text.Json;
using System.Text.Json.Serialization;
using Elynt.Core.Connection;

namespace Elynt.Core.Checks;

/// <summary>
/// The last result of each test the user starts on PC checks, or null for a test not run yet. Whole-PC, like every
/// finding, so any administrator account sees them, and kept across restarts. A new test adds its own result here.
/// </summary>
/// <param name="Connection">Check my connection's last run.</param>
/// <param name="Bufferbloat">The bufferbloat test's last run.</param>
/// <param name="MousePolling">The mouse polling test's last run, as the window measured it.</param>
/// <param name="DriverLatency">The driver latency test's last finished run.</param>
public sealed record TestResults(
    ConnectionTestResult? Connection = null,
    BufferbloatResult? Bufferbloat = null,
    MousePollingResult? MousePolling = null,
    DriverLatencyResult? DriverLatency = null)
{
    public static TestResults None { get; } = new();
}

/// <summary>
/// How far a test the user started has got, sent as it runs. Every test sends this one kind of progress.
/// </summary>
/// <param name="TestId">Which test: <see cref="TestIds"/>.</param>
/// <param name="Step">What it is doing now, in plain words: "Pinging your router and your ISP".</param>
/// <param name="SecondsLeft">Seconds until this step ends.</param>
/// <param name="Fraction">How far the whole test has got, from 0 to 1.</param>
public sealed record TestProgress(string TestId, string Step, int SecondsLeft, double Fraction)
{
    /// <summary>The user does something now, such as running a web speed test, and the test's card says how.</summary>
    public bool UserActs { get; init; }
}

/// <summary>The ids of the tests the user starts, as their progress and results carry them.</summary>
public static class TestIds
{
    public const string Connection = "connection";
    public const string Bufferbloat = "bufferbloat";
    public const string MousePolling = "mouse-polling";
    public const string DriverLatency = "driver-latency";
}

/// <summary>Where the tests' last results are kept for the whole PC.</summary>
public interface ITestResultStore
{
    TestResults Load();

    /// <summary>Changes the results in one step, so two accounts' tests finishing together both keep theirs.</summary>
    void Update(Func<TestResults, TestResults> change);
}

/// <summary>
/// The tests' last results held in memory, forgotten when the Engine goes: the tests' store, and the Engine's when it
/// is given none.
/// </summary>
public sealed class InMemoryTestResultStore : ITestResultStore
{
    private readonly Lock _gate = new();
    private string? _json;

    // Round-trips through JSON so tests exercise the same serialization as the file store.
    public TestResults Load()
    {
        lock (_gate)
            return _json is null ? TestResults.None : TestResultJson.Deserialize(_json) ?? TestResults.None;
    }

    public void Update(Func<TestResults, TestResults> change)
    {
        lock (_gate)
            _json = TestResultJson.Serialize(change(_json is null ? TestResults.None : TestResultJson.Deserialize(_json) ?? TestResults.None));
    }
}

/// <summary>The tests' last results in one JSON file, replaced atomically on every change.</summary>
public sealed class JsonFileTestResultStore(string path) : ITestResultStore
{
    // One store serves every connection's Engine.
    private readonly Lock _gate = new();

    public TestResults Load()
    {
        lock (_gate)
            return Read();
    }

    public void Update(Func<TestResults, TestResults> change)
    {
        lock (_gate)
            AtomicFile.Write(path, TestResultJson.Serialize(change(Read())));
    }

    private TestResults Read()
    {
        if (!File.Exists(path))
            return TestResults.None;
        try
        {
            return TestResultJson.Deserialize(File.ReadAllText(path)) ?? TestResults.None;
        }
        catch (JsonException)
        {
            // A damaged file only forgets the last results: each test shows as not run until it runs again.
            return TestResults.None;
        }
    }
}

internal static class TestResultJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(TestResults results) => JsonSerializer.Serialize(results, Options);

    public static TestResults? Deserialize(string json) => JsonSerializer.Deserialize<TestResults>(json, Options);
}
