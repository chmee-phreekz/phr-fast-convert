using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using PhrFastConvert.Core;

namespace PhrFastConvert;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Meldet alle Eigenschaften als geändert. Bei so wenigen Feldern ist das am einfachsten.</summary>
    protected void Changed() => PropertyChanged?.Invoke(this, new(null));

    protected void Changed(params string[] names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

public sealed record Choice(string Group, string Name, string Detail, bool IsSelected, Action Select)
{
    /// <summary>Eindeutiger Name für Screenreader, etwa „Denoising Aus“.</summary>
    public string SpokenName => $"{Group} {Name}";
}

public sealed class SlotViewModel(int number, Preset preset, Action changed) : Observable
{
    private bool _isOpen, _isDropTarget;
    private string _hexText = preset.Color;

    public int Number => number;
    public string Label => $"P{number}";
    public Preset Preset { get; private set; } = preset;

    public bool IsOpen { get => _isOpen; set { _isOpen = value; Changed(); } }
    public bool IsDropTarget { get => _isDropTarget; set { if (_isDropTarget != value) { _isDropTarget = value; Changed(); } } }
    public bool IsHighlighted => _isOpen || _isDropTarget;

    public string Name { get => Preset.Name; set => Set(Preset with { Name = value }); }
    public bool HasNoName => Preset.Name.Length == 0;
    public bool IsVideo => !Preset.IsAudioOnly;

    public string TextColor => HexColor.TextOn(Preset.Color);
    public bool HexIsValid => HexColor.TryNormalize(_hexText, out _);

    /// <summary>Farbe aus dem Colorpicker.</summary>
    public string Color { get => Preset.Color; set { _hexText = value; SetColor(value); } }

    /// <summary>Text im Hex-Feld. Er bleibt beim Tippen unangetastet, auch wenn er noch keine Farbe ergibt.</summary>
    public string HexText
    {
        get => _hexText;
        set
        {
            _hexText = value;
            SetColor(HexColor.TryNormalize(value, out var hex) ? hex : Preset.Color);
        }
    }

    public void ResetHexText()
    {
        _hexText = Preset.Color;
        Changed(nameof(HexText), nameof(HexIsValid));
    }

    private void SetColor(string hex)
    {
        Preset = Preset with { Color = hex };
        Changed(nameof(Preset), nameof(Color), nameof(TextColor), nameof(HexText), nameof(HexIsValid));
        changed();
    }

    public IEnumerable<Choice> Targets => Enum.GetValues<Target>().Select(t =>
    {
        var (name, detail) = t switch
        {
            Target.Original => ("Wie Original", "Unverändert"),
            Target.AudioOnly => ("Nur Audio", "MP3, 192 kbit/s"),
            _ => (Preset.VideoTargets[t].Name, $"{Preset.VideoTargets[t].Width} × {Preset.VideoTargets[t].Height}"),
        };
        return Option("Ziel", name, detail, p => p with { Target = t });
    });

    public IEnumerable<Choice> Qualities => Enum.GetValues<Quality>().Select(q =>
        Option("Bitrate", q.ToString(), (Preset with { Quality = q }).MbitsText, p => p with { Quality = q }));

    public IEnumerable<Choice> Rates => Enum.GetValues<FrameRate>().Select(r =>
        Option("Bildrate", FrameRates.Name(r), "", p => p with { FrameRate = r }));

    public IEnumerable<Choice> AudioModes =>
    [
        Option("Ton", "Passthrough", "Unverändert", p => p with { Audio = AudioMode.Passthrough }),
        Option("Ton", "AAC Stereo", "Normalisiert, 160 kbit/s", p => p with { Audio = AudioMode.Aac }),
    ];

    public IEnumerable<Choice> DenoiseLevels =>
    [
        Option("Denoising", "Aus", "", p => p with { Denoise = Denoise.Off }),
        Option("Denoising", "Leicht", "", p => p with { Denoise = Denoise.Light }),
        Option("Denoising", "Stark", "", p => p with { Denoise = Denoise.Strong }),
    ];

    public IEnumerable<Choice> SuperscaleModes =>
    [
        Option("Superscaling", "Aus", "", p => p with { Superscale = false }),
        Option("Superscaling", "An", "", p => p with { Superscale = true }),
    ];

    public string Info => IsVideo
        ? (Preset.FixedSize is { } v
              ? $"Breiter als 16:9: Breite fest {v.Width}. Schmaler als 16:9: Höhe fest {v.Height}."
              : "Die Auflösung bleibt, die Bitrate richtet sich nach ihr. Superscaling hat hier keine Wirkung.")
          + " Pixel immer 1:1. Bilder werden PNG, ohne Denoising."
          + (Preset.Audio == AudioMode.Passthrough ? " PCM-Ton wird zu AAC, weil MP4 ihn nicht zuverlässig abspielt." : "")
        : "Ton als MP3 Stereo mit 192 kbit/s, normalisiert auf −3 dBFS.";

    // Die Änderung gilt immer für den aktuellen Stand. So geht nichts verloren, was sich seit dem Anzeigen geändert hat.
    private Choice Option(string group, string name, string detail, Func<Preset, Preset> change) =>
        new(group, name, detail, change(Preset) == Preset, () => Set(change(Preset)));

    private void Set(Preset next)
    {
        Preset = next;
        Changed();
        changed();
    }
}

public enum JobState { Waiting, Running, Done, Failed }

public sealed class JobViewModel(string source, int slot, Preset preset) : Observable
{
    public string Source => source;
    public int Slot => slot;
    public Preset Preset => preset;
    public string FileName { get; private set; } = Path.GetFileName(source);
    public JobState State { get; private set; }
    public double Progress { get; private set; }
    private string _error = "";

    public string Status => State switch
    {
        JobState.Waiting => "Wartet",
        JobState.Running => Progress > 0 ? $"{Progress:P0}" : "Wird vorbereitet",
        JobState.Done => "Fertig",
        _ => _error,
    };

    public void Start() { State = JobState.Running; Changed(); }
    public void Report(double progress) { if (State == JobState.Running) { Progress = progress; Changed(); } }
    public void Finish(string output) { State = JobState.Done; Progress = 1; FileName = Path.GetFileName(output); Changed(); }
    public void Fail(string error) { State = JobState.Failed; Progress = 0; _error = error; Changed(); }
}

public sealed class MainViewModel : Observable
{
    private static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(3);

    private readonly PresetStore _store;
    private readonly Converter? _converter;
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public MainViewModel(PresetStore store, Converter? converter)
    {
        _store = store;
        _converter = converter;
        Slots = store.Load().Select((p, i) => new SlotViewModel(i + 1, p, SaveSoon)).ToArray();
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    public IReadOnlyList<SlotViewModel> Slots { get; }
    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public SlotViewModel? Open { get; private set; }
    public bool IsRunning => _cancel is not null;
    public bool ShowSettings => Open is not null;
    public bool ShowProgress => Open is null && Jobs.Count > 0;
    public string StopLabel => IsRunning ? "Abbrechen" : "Schließen";

    private string _saveError = "";

    public string Summary
    {
        get
        {
            var failed = Jobs.Count(j => j.State == JobState.Failed);
            if (IsRunning) return $"Datei {Math.Min(Jobs.Count, Jobs.Count(j => j.State is JobState.Done or JobState.Failed) + 1)} von {Jobs.Count}";
            return (failed == 0 ? "Alle Dateien liegen im Ordner der Originale." : $"{failed} von {Jobs.Count} Dateien fehlgeschlagen.") + _saveError;
        }
    }

    public void Toggle(SlotViewModel slot)
    {
        var next = Open == slot ? null : slot;
        if (Open is not null) Open.IsOpen = false;
        Open = next;
        if (Open is not null) Open.IsOpen = true;
        Changed();
    }

    public void CloseSettings()
    {
        if (Open is not null) Toggle(Open);
    }

    public void Add(SlotViewModel slot, IEnumerable<string> files)
    {
        if (!IsRunning) Jobs.Clear();
        foreach (var file in files) Jobs.Add(new(file, slot.Number, slot.Preset));
        CloseSettings();
        if (!IsRunning && Jobs.Count > 0) _work = RunAsync();
        Changed();
    }

    /// <summary>Bricht ab, wartet auf das Aufräumen und blendet den Fortschritt aus.</summary>
    public async Task StopAsync()
    {
        _cancel?.Cancel();
        await _work;
        if (IsRunning) return;
        Jobs.Clear();
        Changed();
    }

    private async Task RunAsync()
    {
        using var cancel = _cancel = new CancellationTokenSource();
        try
        {
            while (Jobs.FirstOrDefault(j => j.State == JobState.Waiting) is { } job)
            {
                job.Start();
                Changed();
                try
                {
                    if (_converter is null) throw new ConversionException("FFmpeg fehlt. ffmpeg.exe und ffprobe.exe gehören in den Ordner „ffmpeg“ neben der App.");
                    job.Finish(await _converter.ConvertAsync(job.Source, job.Slot, job.Preset, new Progress<double>(job.Report), cancel.Token));
                }
                catch (Exception e) when (e is ConversionException or IOException or UnauthorizedAccessException or Win32Exception)
                {
                    job.Fail(e.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { _cancel = null; }

        Changed();
        if (!cancel.IsCancellationRequested && Jobs.All(j => j.State == JobState.Done)) _ = HideLaterAsync(Jobs.ToArray());
    }

    private async Task HideLaterAsync(JobViewModel[] finished)
    {
        await Task.Delay(HideDelay);
        if (IsRunning || !Jobs.SequenceEqual(finished)) return;
        Jobs.Clear();
        Changed();
    }

    // Beim Ziehen im Colorpicker kommen viele Änderungen. Gespeichert wird erst nach einer kurzen Pause.
    private void SaveSoon()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        if (!_saveTimer.IsEnabled) return;
        _saveTimer.Stop();
        try { _store.Save(Slots.Select(s => s.Preset)); _saveError = ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _saveError = " Presets nicht gespeichert: " + e.Message; }
    }
}
