using System.Reflection;
using System.Runtime.InteropServices;

namespace Elynt.Windows.Tests;

/// <summary>
/// The AMD and Intel bridges against every function the service declares for them. A name missing from a bridge would
/// otherwise only show on a real AMD or Intel PC, as that feature quietly unavailable. Runs where
/// build/build-bridges.ps1 put the bridges beside the tests (CI does); skipped elsewhere.
/// </summary>
public sealed class BridgeExportsTests
{
    public static TheoryData<string> Bridges => new() { "elynt_adlx.dll", "elynt_igcl.dll" };

    [Theory]
    [MemberData(nameof(Bridges))]
    public void Every_function_the_service_declares_is_exported_by_the_bridge(string bridge)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var path = Path.Combine(AppContext.BaseDirectory, bridge);
        Assert.SkipUnless(File.Exists(path), $"{bridge} isn't built here; build/build-bridges.ps1 builds it.");

        var declared = Declared(bridge);
        Assert.NotEmpty(declared);

        var handle = NativeLibrary.Load(path);
        try
        {
            Assert.DoesNotContain(declared, name => !NativeLibrary.TryGetExport(handle, name, out _));
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static List<string> Declared(string bridge) =>
        typeof(AdlxGpuTuning).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(method => (method.Name, Import: method.GetCustomAttribute<LibraryImportAttribute>()))
            .Where(found => found.Import?.LibraryName == bridge)
            .Select(found => found.Import!.EntryPoint ?? found.Name)
            .Distinct()
            .Order()
            .ToList();
}
