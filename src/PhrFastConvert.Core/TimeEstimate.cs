namespace PhrFastConvert.Core;

/// <summary>Schätzt aus dem bisherigen Tempo, wie lange eine Konvertierung insgesamt dauert.</summary>
public sealed class TimeEstimate
{
    private (double Progress, TimeSpan Time)? _first;

    /// <summary>Geschätzte Gesamtzeit, null solange noch zu wenig bekannt ist.</summary>
    public TimeSpan? Total { get; private set; }

    /// <param name="elapsed">Zeit seit dem Start der Datei.</param>
    public void Report(double progress, TimeSpan elapsed)
    {
        if (progress <= 0) return;
        // Pegelmessung und das Laden der Modelle zählen nicht zum Tempo, deshalb beginnt die Messung beim ersten Fortschritt.
        var (firstProgress, firstTime) = _first ??= (progress, elapsed);
        double done = progress - firstProgress, seconds = (elapsed - firstTime).TotalSeconds;
        if (done >= 0.01 && seconds >= 3) Total = elapsed + TimeSpan.FromSeconds((1 - progress) * seconds / done);
    }

    public TimeSpan? Remaining(TimeSpan elapsed) => Total is { } t ? (t > elapsed ? t - elapsed : TimeSpan.Zero) : null;

    /// <summary>Zum Beispiel „42 % · insgesamt 2:20 · Rest 1:20“.</summary>
    public string Describe(double progress, TimeSpan elapsed) =>
        $"{(int)(progress * 100)} %" + (Total is { } total ? $" · insgesamt {Text(total)} · Rest {Text(Remaining(elapsed)!.Value)}" : "");

    /// <summary>Gesamtzeit und Restzeit, zum Beispiel „2:20 / 1:20“. Leer, solange noch zu wenig bekannt ist.</summary>
    public string Times(TimeSpan elapsed) => Total is { } total ? $"{Text(total)} / {Text(Remaining(elapsed)!.Value)}" : "";

    public static string Text(TimeSpan time)
    {
        var seconds = (long)Math.Ceiling(time.TotalSeconds);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
}
