using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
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

/// <summary>Eintrag einer Auswahlliste. Der Text kann sich ändern, etwa die Bitrate mit der Auflösung.</summary>
public sealed class Option(object value, string label) : Observable
{
    private string _label = label;
    public object Value => value;
    public string Label { get => _label; set { if (_label != value) { _label = value; Changed(nameof(Label)); } } }
    public override string ToString() => _label;
}

/// <summary>Ein Quadrat. Es zeigt immer das gespeicherte Preset, und genau damit wird auch konvertiert.</summary>
public sealed class SlotViewModel(int number, Preset preset) : Observable
{
    private bool _isOpen, _isDropTarget, _isBusy;
    private Preset _preset = preset;
    private MediaInfo? _source;

    public int Number => number;
    public string Label => $"P{number}";
    public Preset Preset { get => _preset; set { _preset = value; Changed(); } }

    public bool IsOpen { get => _isOpen; set { _isOpen = value; Changed(); } }
    public bool IsDropTarget { get => _isDropTarget; set { if (_isDropTarget != value) { _isDropTarget = value; Changed(); } } }
    public bool IsHighlighted => _isOpen || _isDropTarget;
    /// <summary>Mit diesem Preset wird gerade konvertiert.</summary>
    public bool IsBusy { get => _isBusy; set { if (_isBusy != value) { _isBusy = value; Changed(nameof(IsBusy)); } } }
    /// <summary>Die Datei, die gerade läuft. Sie ersetzt „orig“ auf dem Knopf durch echte Werte.</summary>
    public MediaInfo? Source { set { _source = value; Changed(nameof(Summary)); } }
    /// <summary>Mit geschützten Leerzeichen, damit eine Zeile nur nach dem Komma umbricht und nicht vor „leicht“.</summary>
    public IReadOnlyList<string> Summary => _preset.SummaryFor(_source)
        .Select(line => line.Replace("Denoise ", "Denoise\u00A0").Replace("Schärfen ", "Schärfen\u00A0")).ToArray();
    public string TextColor => HexColor.TextOn(Preset.Color);
    /// <summary>Etwas heller als das Preset, damit auch dunkle Farben sichtbar leuchten.</summary>
    public string GlowColor => HexColor.Lighten(Preset.Color, 0.3);
}

/// <summary>Die Einstellungen des geöffneten Quadrats. Sie gelten erst nach dem Speichern.</summary>
public sealed class EditorViewModel(SizeConfig config) : Observable
{
    private Preset _draft = Preset.Defaults[0];
    private string _hexText = "", _label = "", _error = "";

    public Preset Draft => _draft;
    public string Heading => $"Name von {_label}";
    public string Error { get => _error; set { _error = value; Changed(); } }
    public bool HasError => _error.Length > 0;

    public void Load(SlotViewModel slot)
    {
        _draft = slot.Preset;
        _label = slot.Label;
        _hexText = _draft.Color;
        _error = "";
        Refresh();
    }

    public IReadOnlyList<Option> TargetList { get; } =
    [
        new(Targets.Original, "Wie Original"),
        .. config.Sizes.Select(s => new Option(s.Name, $"{s.Name}  {s.Width} × {s.Height}")),
        new(Targets.AudioOnly, "Nur Audio"),
    ];

    public IReadOnlyList<Option> Rates { get; } = Enum.GetValues<FrameRate>().Select(r => new Option(r, FrameRates.Name(r))).ToArray();
    public IReadOnlyList<Option> Qualities { get; } = Enum.GetValues<Quality>().Select(q => new Option(q, q.ToString())).ToArray();
    public IReadOnlyList<Option> AudioModes { get; } = [new(AudioMode.Aac, "AAC, normalisiert"), new(AudioMode.Passthrough, "Passthrough")];
    public IReadOnlyList<Option> AudioFormats { get; } = Enum.GetValues<AudioFormat>().Select(f => new Option(f, Preset.Describe(f))).ToArray();
    public IReadOnlyList<Option> DenoiseLevels { get; } = [new(Denoise.Off, "Aus"), new(Denoise.Light, "Leicht"), new(Denoise.Strong, "Stark")];
    public IReadOnlyList<Option> SuperscaleModes { get; } = [new(false, "Aus"), new(true, "An")];

    public IReadOnlyList<Option> SharpenLevels { get; } = [new(Sharpen.Off, "Aus"), new(Sharpen.Light, "Leicht"), new(Sharpen.Medium, "Mittel")];

    public string Name { get => _draft.Name; set => Set(_draft with { Name = value }); }
    public bool HasNoName => _draft.Name.Length == 0;
    /// <summary>Null kommt von der Auswahlliste, wenn die gespeicherte Größe nicht mehr in der Config-Datei steht.</summary>
    public string? Target { get => _draft.Target; set { if (value is not null) Set(_draft with { Target = value }); } }
    public FrameRate Rate { get => _draft.FrameRate; set => Set(_draft with { FrameRate = value }); }
    public Quality Quality { get => _draft.Quality; set => Set(_draft with { Quality = value }); }
    public AudioMode Audio { get => _draft.Audio; set => Set(_draft with { Audio = value }); }
    public AudioFormat AudioFormat { get => _draft.AudioFormat; set => Set(_draft with { AudioFormat = value }); }
    public Denoise Denoise { get => _draft.Denoise; set => Set(_draft with { Denoise = value }); }
    public bool Superscale { get => _draft.Superscale; set => Set(_draft with { Superscale = value }); }

    public Sharpen Sharpen { get => _draft.Sharpen; set => Set(_draft with { Sharpen = value }); }

    public bool IsVideo => !_draft.IsAudioOnly;
    public bool IsAudioOnly => _draft.IsAudioOnly;
    /// <summary>Ohne feste Zielgröße gibt es nichts zu vergrößern.</summary>
    public bool CanSuperscale => _draft.FixedSize is not null;

    public string TargetInfo => _draft.IsAudioOnly
        ? $"Ton als {Preset.Describe(_draft.AudioFormat)}, Stereo, normalisiert auf −3 dBFS."
        : (_draft.FixedSize is { } v
              ? $"Breiter als {v.Width} × {v.Height}: Die Breite ist fest. Schmaler: Die Höhe ist fest."
              : "Die Auflösung bleibt, die Bitrate richtet sich nach ihr. Superscaling hat hier keine Wirkung.")
          + " Pixel immer 1:1. Bilder werden PNG, ohne Denoising.";

    public bool HexIsValid => HexColor.TryNormalize(_hexText, out _);

    /// <summary>Farbe aus dem Colorpicker.</summary>
    public string Color { get => _draft.Color; set { _hexText = value; Set(_draft with { Color = value }); } }

    /// <summary>Text im Hex-Feld. Er bleibt beim Tippen unangetastet, auch wenn er noch keine Farbe ergibt.</summary>
    public string HexText
    {
        get => _hexText;
        set
        {
            _hexText = value;
            Set(_draft with { Color = HexColor.TryNormalize(value, out var hex) ? hex : _draft.Color });
        }
    }

    public void ResetHexText()
    {
        _hexText = _draft.Color;
        Changed(nameof(HexText), nameof(HexIsValid));
    }

    private void Set(Preset next)
    {
        _draft = next;
        Refresh();
    }

    private void Refresh()
    {
        foreach (var option in Qualities)
            option.Label = IsVideo ? $"{option.Value}  {(_draft with { Quality = (Quality)option.Value }).MbitsText}" : $"{option.Value}";
        Changed();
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
    private readonly Stopwatch _time = new();
    private readonly TimeEstimate _estimate = new();

    /// <summary>Gesamtzeit und Restzeit.</summary>
    public string Times => _estimate.Times(_time.Elapsed) is { Length: > 0 } times ? times : "–";
    /// <summary>Auflösung, Bildrate und Codecs der Quelle.</summary>
    public SourceSummary Original { get; private set; } = SourceSummary.Unknown;
    public string Failure => $"{Path.GetFileName(source)}: {_error}";

    public void Start() { State = JobState.Running; _time.Start(); Changed(); }
    /// <summary>Lässt die Restzeit auch zwischen zwei Fortschrittsmeldungen weiterlaufen.</summary>
    public void Tick() { if (State == JobState.Running) Changed(nameof(Times)); }
    public void Describe(MediaInfo info) { Original = SourceSummary.Of(info); Changed(); }
    public void Report(double progress) { if (State == JobState.Running) { _estimate.Report(progress, _time.Elapsed); Progress = progress; Changed(); } }
    public void Finish(string output) { State = JobState.Done; _time.Stop(); Progress = 1; FileName = Path.GetFileName(output); Changed(); }
    public void Fail(string error) { State = JobState.Failed; Progress = 0; _error = error; Changed(); }
}

/// <summary>Einer der drei kleinen Balken neben dem Fortschritt.</summary>
public sealed class StageBar(string letter, string name, string color) : Observable
{
    public const double MaxHeight = 36;
    private double? _share;
    public string Letter => letter;
    public string Name => name;
    public string Color => color;
    public string Text => _share is { } s ? $"{s:0%}" : "–";
    public double Height => MaxHeight * (_share ?? 0);
    public void Show(double? share) { _share = share; Changed(); }
}

public sealed class MainViewModel : Observable
{
    private static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(3);

    private readonly PresetStore _store;
    private readonly Converter? _converter;
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private readonly Stopwatch _total = new();
    private StageMeter _meter = new();
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainViewModel(SizeConfig config, PresetStore store, Converter? converter)
    {
        _store = store;
        Editor = new(config);
        ConfigError = config.Error;
        _converter = converter;
        Slots = store.Load().Select((p, i) => new SlotViewModel(i + 1, p)).ToArray();
        _clock.Tick += async (_, _) =>
        {
            foreach (var job in Jobs) job.Tick();
            var meter = _meter;
            // Eigener Thread: Die des Thread-Pools warten unter Windows oft auf Ausgaben von FFmpeg.
            var shares = await Task.Factory.StartNew(meter.Sample, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (meter == _meter) ShowShares(shares);
        };
    }

    public IReadOnlyList<SlotViewModel> Slots { get; }
    public EditorViewModel Editor { get; }
    public string ConfigError { get; }
    public bool HasConfigError => ConfigError.Length > 0;
    public string ConfigPath => SizeConfig.DefaultPath;
    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public SlotViewModel? Open { get; private set; }
    public bool IsRunning => _cancel is not null;
    public bool ShowSettings => Open is not null;
    public bool ShowProgress => Open is null && Jobs.Count > 0;
    /// <summary>Wofür die Rechenzeit pro Bild gerade draufgeht.</summary>
    public IReadOnlyList<StageBar> Stages { get; } =
    [
        new("D", "Decode: Original lesen", "#C99A66"),
        new("C", "Calculate: Denoise, Superscaling, Skalieren, Schärfen", "#B96A66"),
        new("E", "Encode: Zieldatei schreiben", "#7FA67A"),
    ];

    private void ShowShares(StageShares? shares)
    {
        Stages[0].Show(shares?.Decode);
        Stages[1].Show(shares?.Calculate);
        Stages[2].Show(shares?.Encode);
    }

    public string StopLabel => IsRunning ? "Abbrechen" : "Schließen";

    /// <summary>Die Datei, die gerade läuft, sonst null.</summary>
    private JobViewModel? Current => IsRunning ? Jobs.FirstOrDefault(j => j.State == JobState.Running) : null;

    // Nach dem Ende bleiben die Angaben einer einzelnen Datei stehen, bei mehreren Dateien steht dort nur das Ergebnis.
    private JobViewModel? Shown => Current ?? (Jobs.Count == 1 ? Jobs[0] : null);
    public string Position => Shown is { } job ? $"{Jobs.IndexOf(job) + 1}/{Jobs.Count}" : $"{Jobs.Count}/{Jobs.Count}";
    public string Title
    {
        get
        {
            if (Current is { } job) return job.FileName;
            if (Failures.Count > 0) return Jobs.Count == 1 ? "Datei fehlgeschlagen" : $"{Failures.Count} von {Jobs.Count} Dateien fehlgeschlagen";
            return Jobs.Count == 1 ? Jobs[0].FileName : $"{Jobs.Count} Dateien fertig";
        }
    }
    public SourceSummary Original => Shown?.Original ?? SourceSummary.Unknown;
    public string Times => Current?.Times ?? TimeEstimate.Text(_total.Elapsed);
    public double Progress => Current?.Progress ?? 1;
    public string Percent => Current is { Progress: <= 0 } ? "Wird vorbereitet" : IsRunning ? $"{(int)(Progress * 100)} %" : "Fertig";

    /// <summary>Fehlgeschlagene Dateien mit Grund, sie stehen unter dem Balken.</summary>
    public IReadOnlyList<string> Failures => Jobs.Where(j => j.State == JobState.Failed).Select(j => j.Failure).ToArray();
    public bool HasFailures => Failures.Count > 0;

    private void Job_Changed(object? sender, PropertyChangedEventArgs e) => Changed(nameof(Original), nameof(Times), nameof(Progress), nameof(Percent));

    /// <summary>Öffnet oder schließt die Einstellungen. Nicht gespeicherte Änderungen verfallen.</summary>
    public void Toggle(SlotViewModel slot)
    {
        var next = Open == slot ? null : slot;
        if (Open is not null) Open.IsOpen = false;
        Open = next;
        if (Open is not null)
        {
            Open.IsOpen = true;
            Editor.Load(Open);
        }
        Changed();
    }

    public void SaveSettings()
    {
        if (Open is not { } slot) return;
        try
        {
            _store.Save(Slots.Select(s => s == slot ? Editor.Draft : s.Preset));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Editor.Error = "Preset nicht gespeichert: " + e.Message;
            return;
        }
        slot.Preset = Editor.Draft;
        CloseSettings();
    }

    private void CloseSettings()
    {
        if (Open is not null) Toggle(Open);
    }

    public void Add(SlotViewModel slot, IEnumerable<string> files)
    {
        if (!IsRunning) Jobs.Clear();
        foreach (var file in files)
        {
            var job = new JobViewModel(file, slot.Number, slot.Preset);
            job.PropertyChanged += Job_Changed;
            Jobs.Add(job);
        }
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
        _clock.Start();
        _total.Restart();
        try
        {
            while (Jobs.FirstOrDefault(j => j.State == JobState.Waiting) is { } job)
            {
                job.Start();
                _meter = new();
                ShowShares(null);
                foreach (var slot in Slots) (slot.IsBusy, slot.Source) = (slot.Number == job.Slot, null);
                Changed();
                try
                {
                    if (_converter is null) throw new ConversionException("FFmpeg fehlt. ffmpeg.exe und ffprobe.exe gehören in den Ordner „ffmpeg“ neben der App.");
                    job.Finish(await _converter.ConvertAsync(job.Source, job.Slot, job.Preset, new Progress<double>(job.Report), cancel.Token, _meter,
                        info => _ui.InvokeAsync(() => { job.Describe(info); if (job.State == JobState.Running) Slots[job.Slot - 1].Source = info; })));
                }
                catch (Exception e) when (e is ConversionException or IOException or UnauthorizedAccessException or Win32Exception)
                {
                    job.Fail(e.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { _cancel = null; _clock.Stop(); _total.Stop(); foreach (var slot in Slots) (slot.IsBusy, slot.Source) = (false, null); }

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
}
