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

    /// <summary>Zum Beispiel „42 % · noch etwa 1:20 · insgesamt etwa 2:20“.</summary>
    public string Describe(double progress, TimeSpan elapsed) =>
        $"{(int)(progress * 100)} %" + (Total is { } total ? $" · noch etwa {Text(Remaining(elapsed)!.Value)} · insgesamt etwa {Text(total)}" : "");

    public static string Text(TimeSpan time)
    {
        var seconds = (long)Math.Ceiling(time.TotalSeconds);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
}
