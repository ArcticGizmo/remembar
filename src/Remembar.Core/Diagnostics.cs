using System.Text;

namespace Remembar;

/// <summary>
/// The sink for exceptions that are <b>deliberately swallowed</b> (lifted from hypertree). Store writes,
/// registry reads and toast calls are best-effort and must never fault the caller, but dropping every
/// failure silently leaves a field bug with no trace. Route those catches through <see cref="Swallowed"/>:
/// behaviour is unchanged, and a timestamped record lands in <c>diagnostics.log</c> beside the state.
/// </summary>
/// <remarks>
/// Lives in the root <c>Remembar</c> namespace so every layer reaches it without a using. Never throws.
/// The file rolls to a single <c>.1</c> generation past <see cref="MaxBytes"/>.
/// </remarks>
public static class Diagnostics
{
    private const long MaxBytes = 128 * 1024;
    private static readonly object Gate = new();

    public static string FilePath => Store.StateDirectory.Combine("diagnostics.log");

    /// <summary>Record an exception a best-effort catch is about to swallow. <paramref name="context"/> is a
    /// short, stable label for the call site (e.g. <c>"TodoStore.Save"</c>).</summary>
    public static void Swallowed(Exception ex, string context) => Write(context, ex.ToString());

    /// <summary>Record a notable event that has no exception of its own.</summary>
    public static void Note(string context) => Write(context, null);

    private static void Write(string context, string? detail)
    {
        try
        {
            string entry = $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}  [{context}]{Environment.NewLine}" +
                           (detail is null ? "" : $"{detail}{Environment.NewLine}") + Environment.NewLine;
            lock (Gate)
            {
                string path = FilePath;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes) File.Move(path, path + ".1", overwrite: true);
                }
                catch { /* rolling is best-effort */ }
                File.AppendAllText(path, entry, Encoding.UTF8);
            }
        }
        catch
        {
            // Nowhere left to report to, and it must never fault the best-effort caller.
        }
    }
}
