namespace Remembar.Store;

/// <summary>
/// The one place Remembar resolves its state directory: <c>%APPDATA%\Remembar</c>, or wherever
/// <see cref="OverrideVariable"/> points. Every persisted file (to-dos, settings, diagnostics) resolves
/// through here, so a redirect moves all of them together (the hypertree lesson: a store that hard-codes
/// <c>%APPDATA%</c> silently splits a redirected install's state across two folders).
/// </summary>
public static class StateDirectory
{
    /// <summary>Environment variable that relocates the whole state directory, for a scratch or test copy.</summary>
    public const string OverrideVariable = "REMEMBAR_STATE_DIR";

    private static string? _override;

    /// <summary>Redirect the state directory within this process, or back to the default with null. Tests only.</summary>
    internal static void Override(string? dir) => _override = dir;

    /// <summary>The resolved state directory, created on demand.</summary>
    public static string Path
    {
        get
        {
            string dir = _override
                         ?? NonEmpty(Environment.GetEnvironmentVariable(OverrideVariable))
                         ?? System.IO.Path.Combine(
                             Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DefaultFolderName);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// <c>Remembar</c> for a release build, <c>Remembar (Dev)</c> for a Debug one, so running the dev build never
    /// touches the real list (perch's <c>AppProfile</c> idea).
    /// </summary>
    public static string DefaultFolderName =>
#if DEBUG
        "Remembar (Dev)";
#else
        "Remembar";
#endif

    /// <summary>Full path to <paramref name="fileName"/> within the state directory.</summary>
    public static string Combine(string fileName) => System.IO.Path.Combine(Path, fileName);

    /// <summary>
    /// Writes <paramref name="contents"/> atomically: a sibling temp file, then a single replace, so a reader
    /// or a crash mid-write never sees a half-written file.
    /// </summary>
    public static void WriteAtomic(string path, string contents)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
