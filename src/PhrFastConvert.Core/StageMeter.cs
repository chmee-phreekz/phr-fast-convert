using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace PhrFastConvert.Core;

/// <summary>Anteile an der Rechenzeit pro Bild, zusammen 1.</summary>
public sealed record StageShares(double Decode, double Calculate, double Encode);

/// <summary>
/// Misst, wie sich der Aufwand auf Decode, Calculate (Denoise, Skalieren, Superscaling) und Encode verteilt.
/// FFmpeg läuft dabei unverändert: Gelesen wird nur ab und zu, wie viel Rechenzeit seine Threads verbraucht haben.
/// Rechenzeit der CPU zählt geteilt durch die Zahl der Kerne, Zeit auf der Grafikkarte zählt ganz. So sind beide vergleichbar.
/// </summary>
public sealed class StageMeter
{
    internal enum Role { Both, Decoder, Encoder }

    private readonly Lock _lock = new();
    private readonly Dictionary<Process, (Role Role, double[] Last)> _running = [];
    private readonly double[] _recent = new double[3];
    private double _gpuSeconds;
    private bool _gpuEncodes;
    private long _lastSample;

    /// <summary>Zeit, die ein Bild auf der Grafikkarte gerechnet wurde.</summary>
    internal void AddGpu(double seconds) { lock (_lock) _gpuSeconds += seconds; }

    /// <summary>Beobachtet einen FFmpeg-Prozess, bis das Ergebnis verworfen wird.</summary>
    internal IDisposable Watch(Process process, Role role, bool gpuEncodes = false)
    {
        lock (_lock)
        {
            _running[process] = (role, new double[3]);
            _gpuEncodes |= gpuEncodes;
            _lastSample = Stopwatch.GetTimestamp();
        }
        return new Watcher(() => { lock (_lock) _running.Remove(process); });
    }

    /// <summary>Verteilung der letzten Sekunden, null solange nichts zu messen ist. Etwa einmal pro Sekunde aufrufen.</summary>
    public StageShares? Sample()
    {
        lock (_lock)
        {
            if (_running.Count == 0) return null;
            for (var i = 0; i < 3; i++) _recent[i] *= 0.7; // ältere Werte verblassen, das glättet die Anzeige
            var now0 = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(_lastSample, now0).TotalSeconds;
            _lastSample = now0;
            var fresh = new double[3];
            fresh[1] = _gpuSeconds;
            _gpuSeconds = 0;
            foreach (var (process, (role, last)) in _running)
            {
                if (Read(process, role) is not { } now) continue;
                for (var i = 0; i < 3; i++)
                {
                    fresh[i] += Math.Max(0, now[i] - last[i]) / Environment.ProcessorCount;
                    last[i] = now[i];
                }
            }
            // Wie lange die Grafikkarte kodiert, verrät FFmpeg nicht. Ihr gehört die Zeit, die Decode und Calculate übrig lassen.
            if (_gpuEncodes) fresh[2] = Math.Max(fresh[2], elapsed - fresh[0] - fresh[1]);
            for (var i = 0; i < 3; i++) _recent[i] += fresh[i];
            var sum = _recent.Sum();
            return sum <= 0 ? null : new(_recent[0] / sum, _recent[1] / sum, _recent[2] / sum);
        }
    }

    private static double[]? Read(Process process, Role role)
    {
        try
        {
            process.Refresh();
            var threads = new List<(string Name, double Seconds)>();
            foreach (var thread in process.Threads.Cast<ProcessThread>().OrderBy(t => t.Id))
            {
                using (thread)
                {
                    try { threads.Add((ThreadName(process.Id, thread.Id), thread.TotalProcessorTime.TotalSeconds)); }
                    catch (Exception e) when (IsGone(e)) { }
                }
            }
            return Split(threads, role, Environment.ProcessorCount);
        }
        catch (Exception e) when (IsGone(e)) { return null; }
    }

    // Prozess oder Thread ist zwischen zwei Aufrufen zu Ende gegangen.
    private static bool IsGone(Exception e) =>
        e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException;

    /// <summary>
    /// Ordnet die Rechenzeit den drei Stufen zu. FFmpeg benennt seine Haupt-Threads (dec…, vf…, enc…), die Helfer der Filter
    /// und von x264 aber nicht. Der Haupt-Thread der Filter rechnet genauso viel wie jeder seiner Helfer, das ergibt ihren Anteil.
    /// </summary>
    internal static double[] Split(IReadOnlyList<(string Name, double Seconds)> threads, Role role, int cores)
    {
        // Unter Linux erben die Helfer den Namen, der Haupt-Thread ist dort der älteste.
        var filter = threads.Where(t => t.Name.StartsWith("vf", StringComparison.Ordinal) || t.Name.StartsWith("fc", StringComparison.Ordinal)).Select(t => t.Seconds).FirstOrDefault();
        var decode = threads.Where(t => t.Name.StartsWith("dec", StringComparison.Ordinal) || t.Name.StartsWith("dmx", StringComparison.Ordinal)
            || t.Name.StartsWith("av:", StringComparison.Ordinal)).Sum(t => t.Seconds);
        var rest = threads.Sum(t => t.Seconds) - decode;
        if (role == Role.Decoder) return [decode, rest, 0];
        var calculate = Math.Min(rest, filter * (cores + 1));
        return role == Role.Encoder ? [0, calculate, rest - calculate + decode] : [decode, calculate, rest - calculate];
    }

    /// <summary>Liest die Zeit eines Bildes aus einer Meldung des FFmpeg-Filters „bench“.</summary>
    internal static double? BenchSeconds(string line)
    {
        var start = line.IndexOf(" t:", StringComparison.Ordinal);
        if (start < 0 || !line.Contains("_bench_", StringComparison.Ordinal)) return null;
        var end = line.IndexOf(' ', start + 3);
        return end > 0 && double.TryParse(line.AsSpan(start + 3, end - start - 3), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null;
    }

    private static string ThreadName(int process, int thread)
    {
        if (!OperatingSystem.IsWindows()) return File.ReadAllText($"/proc/{process}/task/{thread}/comm").Trim();
        const uint queryLimitedInformation = 0x0800;
        var handle = OpenThread(queryLimitedInformation, false, (uint)thread);
        if (handle == 0) return "";
        try
        {
            if (GetThreadDescription(handle, out var text) < 0) return "";
            var name = Marshal.PtrToStringUni(text) ?? "";
            Marshal.FreeHGlobal(text); // LocalFree
            return name;
        }
        catch (EntryPointNotFoundException) { return ""; } // sehr altes Windows 10
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32")] private static extern nint OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32")] private static extern int GetThreadDescription(nint thread, out nint text);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);

    private sealed class Watcher(Action stop) : IDisposable { public void Dispose() => stop(); }
}
