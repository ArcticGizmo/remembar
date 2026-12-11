using System.Runtime.CompilerServices;
using Remembar.Store;

namespace Remembar.Tests;

/// <summary>Points the state directory at a throwaway folder before any test runs, so nothing the suite does
/// (a diagnostics line from a deliberately unreadable file, say) lands in the developer's real %APPDATA%.</summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Init() =>
        StateDirectory.Override(Path.Combine(Path.GetTempPath(), "remembar-tests-state"));
}
