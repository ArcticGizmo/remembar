using System.ComponentModel;
using System.Diagnostics;
using Remembar.Platform;

namespace Remembar.Platform.Windows;

/// <summary>
/// Windows <see cref="IProcessProbe"/>: the pid names a process that hasn't exited and, when the caller knows when its
/// process started, isn't a newer one that inherited the pid. Windows recycles pids quickly, and a Claude Code session
/// file outlives an unclean exit. Claude writes its start a beat after the process starts (1-3 s, perch measured), so
/// a process up to <see cref="Tolerance"/> younger than the record is still the one that wrote it.
/// </summary>
public sealed class ProcessProbe : IProcessProbe
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    public bool IsAlive(int pid, DateTime? startedUtc)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
            if (startedUtc is not { } recorded) return true;
            try { return process.StartTime.ToUniversalTime() - recorded <= Tolerance; }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                return true; // its start can't be read (another user's, or elevated): keep the pid's answer
            }
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Diagnostics.Swallowed(ex, "ProcessProbe.IsAlive");
            return false;
        }
    }
}
