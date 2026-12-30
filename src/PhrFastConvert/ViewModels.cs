using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Shell;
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
/// <param name="hint">Steht nur in der aufgeklappten Liste: was der Eintrag kostet oder bringt.</param>
public sealed class Option(object value, string label, string hint = "") : Observable
{
    private string _label = label;
    public string Hint => hint;
    public object Value => value;
    public string Label { get => _label; set { if (_label != value) { _label = value; Changed(nameof(Label)); } } }
    public override string ToString() => _label;
}

/// <summary>Ein Quadrat. Es zeigt immer das gespeicherte Preset, und genau damit wird auch konvertiert.</summary>
public sealed class SlotViewModel(int number, Preset preset) : Observable
{
    private bool _isOpen, _isBusy, _isPointed, _isDimmed;
    private string _dropText = "";
    private Preset _preset = preset;
    private MediaInfo? _source;

    public int Number => number;
    public string Label => $"P{number}";
    public Preset Preset { get => _preset; set { _preset = value; Changed(); } }

    public bool IsOpen { get => _isOpen; set { _isOpen = value; Changed(); } }
    /// <summary>Steht unten im Quadrat, solange Dateien darüber sind, zum Beispiel „Convert 3 files“.</summary>
    public string DropText { get => _dropText; set { if (_dropText != value) { _dropText = value; Changed(); } } }
    public bool IsDropTarget => _dropText.Length > 0;
    /// <summary>Dateien sind über einem anderen Quadrat.</summary>
    public bool IsDimmed { get => _isDimmed; set { if (_isDimmed != value) { _isDimmed = value; Changed(nameof(IsDimmed)); } } }
    public bool IsHighlighted => _isOpen || IsDropTarget;
    /// <summary>Der untere Bereich gehört zu diesem Quadrat.</summary>
    public bool IsPointed { get => _isPointed; set { if (_isPointed != value) { _isPointed = value; Changed(nameof(IsPointed)); } } }
    /// <summary>Mit diesem Preset wird gerade konvertiert.</summary>
    public bool IsBusy { get => _isBusy; set { if (_isBusy != value) { _isBusy = value; Changed(nameof(IsBusy)); } } }
    /// <summary>Die Datei, die gerade läuft. Sie ersetzt „orig“ auf dem Knopf durch echte Werte.</summary>
    public MediaInfo? Source { set { _source = value; Changed(nameof(Summary)); } }
    /// <summary>Mit geschützten Leerzeichen, damit eine Zeile nur nach dem Komma umbricht und nicht vor „light“.</summary>
    public IReadOnlyList<string> Summary => _preset.SummaryFor(_source)
        .Select(line => line.Replace("Denoise ", "Denoise\u00A0").Replace("Sharpen ", "Sharpen\u00A0").Replace("GPU ", "GPU\u00A0").Replace("x265 ", "x265\u00A0").Replace("-bit", "\u2011bit")).ToArray();
    public string TextColor => HexColor.TextOn(Preset.Color);
    /// <summary>Etwas heller als das Preset, damit auch dunkle Farben sichtbar leuchten.</summary>
    public string GlowColor => HexColor.Mix(Preset.Color, "#FFFFFF", 0.3);
    /// <summary>Dunkler Streifen für die Angaben. Weiß ist darauf bei jeder Presetfarbe lesbar.</summary>
    public string FootColor => HexColor.Mix(Preset.Color, "#141617", 0.84);
}

/// <summary>Die Einstellungen des geöffneten Quadrats. Sie gelten erst nach dem Speichern.</summary>
public sealed class EditorViewModel(SizeConfig config) : Observable
{
    private Preset _draft = Preset.Defaults[0];
    private string _hexText = "", _label = "", _error = "";
    private bool _hasUpscaler = true;

    public Preset Draft => _draft;
    public string Heading => $"Preset {_label}";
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

    /// <summary>Holt Änderungen zurück, die beim Schließen nicht gespeichert waren.</summary>
    public void Restore(Preset draft)
    {
        _draft = draft;
        _hexText = draft.Color;
        Refresh();
    }

    /// <summary>Ohne passende Grafikkarte rechnet die CPU. Das steht dann schon in der Auswahl.</summary>
    public void Apply(Hardware hardware)
    {
        _hasUpscaler = hardware.DirectX12;
        SuperscaleModes[1].Label = _hasUpscaler ? "On" : "On (CPU, slow)";
        Refresh();
    }

    public IReadOnlyList<Option> TargetList { get; } =
    [
        new(Targets.Original, "Original", "keeps the size"),
        .. config.Sizes.Select(s => new Option(s.Name, $"{s.Name}  {s.Width} × {s.Height}")),
        new(Targets.AudioOnly, "Audio only"),
    ];

    public IReadOnlyList<Option> Rates { get; } = Enum.GetValues<FrameRate>().Select(r => new Option(r, FrameRates.Name(r))).ToArray();
    public IReadOnlyList<Option> Qualities { get; } = Enum.GetValues<Quality>().Select(q => new Option(q, q.ToString())).ToArray();
    public IReadOnlyList<Option> AudioModes { get; } = [new(AudioMode.Aac, "AAC, normalized"), new(AudioMode.Passthrough, "Passthrough", "unchanged, only PCM becomes AAC")];
    public IReadOnlyList<Option> AudioFormats { get; } = Enum.GetValues<AudioFormat>().Select(f => new Option(f, Preset.Describe(f))).ToArray();
    public IReadOnlyList<Option> DenoiseLevels { get; } = [new(Denoise.Off, "Off"), new(Denoise.Fast, "Fast", "for light noise"), new(Denoise.Strong, "Strong", "much cleaner, much slower")];
    public IReadOnlyList<Option> SuperscaleModes { get; } = [new(false, "Off"), new(true, "On", "more detail when enlarging, slower")];
    public string SuperscaleInfo => _hasUpscaler
        ? "Enlarges smaller videos and images with Real-ESRGAN on the graphics card."
        : "Enlarges smaller videos and images with Real-ESRGAN. No graphics card with DirectX 12 was found, so the CPU does it. That takes very long for videos.";

    public IReadOnlyList<Option> SharpenLevels { get; } = [new(Sharpen.Off, "Off"), new(Sharpen.Light, "Light"), new(Sharpen.Medium, "Medium")];
    public IReadOnlyList<Option> Codecs { get; } = Enum.GetValues<VideoCodec>().Select(c => new Option(c, Preset.Describe(c), c switch
    {
        VideoCodec.X265 => "better picture, slower",
        VideoCodec.X265TenBit => "keeps HDR, slower",
        _ => "plays everywhere",
    })).ToArray();
    public IReadOnlyList<Option> Encoders { get; } = [new(VideoEncoder.Cpu, "CPU", "best quality"), new(VideoEncoder.Gpu, "GPU", "usually faster")];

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

    public VideoCodec Codec { get => _draft.Codec; set => Set(_draft with { Codec = value }); }
    public VideoEncoder Encoder { get => _draft.Encoder; set => Set(_draft with { Encoder = value }); }
    public Sharpen Sharpen { get => _draft.Sharpen; set => Set(_draft with { Sharpen = value }); }

    public bool IsVideo => !_draft.IsAudioOnly;
    public bool IsAudioOnly => _draft.IsAudioOnly;
    /// <summary>Ohne feste Zielgröße gibt es nichts zu vergrößern.</summary>
    public bool CanSuperscale => _draft.FixedSize is not null;

    public string TargetInfo => _draft.IsAudioOnly
        ? $"{Preset.Describe(_draft.AudioFormat)}, stereo, normalized to −3 dBFS."
        : (_draft.FixedSize is { } v
              ? $"Wider than {v.Width} × {v.Height}: the width is fixed. Narrower: the height is fixed."
              : "The resolution stays, the bitrate follows it. Superscaling has no effect here.")
          + " Pixels are always square. Images become PNG, without denoising.";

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
    public Preset Preset { get; private set; } = preset;
    /// <summary>Name der Quelle, nach dem Ende der Name der neuen Datei.</summary>
    public string FileName => Path.GetFileName(Output ?? source);
    /// <summary>Pfad der fertigen Datei.</summary>
    public string? Output { get; private set; }
    public JobState State { get; private set; }
    public double Progress { get; private set; }
    private readonly Stopwatch _time = new();
    private TimeEstimate _estimate = new();

    /// <summary>Gesamtzeit und Restzeit.</summary>
    public string Times => _estimate.Times(_time.Elapsed) is { Length: > 0 } times ? times : "–";
    public string Remaining => _estimate.Remaining(_time.Elapsed) is { } left ? $"{TimeEstimate.Text(left)} left" : "";
    public TimeSpan Elapsed => _time.Elapsed;
    /// <summary>Auflösung, Bildrate und Codecs der Quelle.</summary>
    public SourceSummary Original { get; private set; } = SourceSummary.Unknown;

    /// <summary>Die laufende Datei steht oben im Fortschritt, alle anderen in der Liste.</summary>
    public bool IsListed => State != JobState.Running;
    public string SlotLabel => $"P{slot}";
    public string SlotColor => HexColor.UnderWhiteText(Preset.Color);
    /// <summary>Rechts in der Zeile: Wartet, Größe vorher und nachher oder der Fehler.</summary>
    public string Status { get; private set; } = "Waiting";
    public string Action => State switch { JobState.Done => "Show in folder", JobState.Failed => "Try again", _ => "Remove" };
    public string ActionName => $"{Action}: {FileName}";

    public void Start() { State = JobState.Running; _time.Restart(); Changed(); }
    /// <summary>Lässt die Restzeit auch zwischen zwei Fortschrittsmeldungen weiterlaufen.</summary>
    public void Tick() { if (State == JobState.Running) Changed(nameof(Times)); }
    public void Describe(MediaInfo info) { Original = SourceSummary.Of(info, Preset); Changed(); }
    public void Report(double progress) { if (State == JobState.Running) { _estimate.Report(progress, _time.Elapsed); Progress = progress; Changed(); } }
    public void Finish(string output) { State = JobState.Done; _time.Stop(); Progress = 1; Output = output; Status = Sizes(source, output); Changed(); }
    public void Fail(string error) { State = JobState.Failed; _time.Stop(); Progress = 0; Status = error.Replace($"file:{source}: ", ""); Changed(); }

    /// <summary>Stellt die Datei noch einmal an, mit dem Preset, wie es jetzt eingestellt ist.</summary>
    public void Retry(Preset current)
    {
        (State, Preset, Status, _estimate, Original) = (JobState.Waiting, current, "Waiting", new(), SourceSummary.Unknown);
        Changed();
    }

    private static string Sizes(string before, string after)
    {
        try { return $"{FileSize.Text(new FileInfo(before).Length)} → {FileSize.Text(new FileInfo(after).Length)}"; }
        catch (IOException) { return "Done"; } // zum Beispiel, wenn das Laufwerk inzwischen getrennt ist
    }
}

/// <summary>Einer der drei kleinen Balken neben dem Fortschritt.</summary>
public sealed class StageBar(string letter, string name, string color) : Observable
{
    public const double MaxHeight = 36;
    private double? _share;
    public string Letter => letter;
    public string Name { get => name; set { name = value; Changed(nameof(Name)); } }
    public string Color => color;
    public string Text => _share is { } s ? $"{s:0%}" : "–";
    public double Height => MaxHeight * (_share ?? 0);
    public void Show(double? share) { _share = share; Changed(); }
}

public sealed class MainViewModel : Observable
{
    /// <summary>So lange lässt sich etwas zurückholen.</summary>
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(5);
    /// <summary>Ab dieser Laufzeit fragt „Cancel“ nach.</summary>
    private static readonly TimeSpan WorthAsking = TimeSpan.FromSeconds(10);

    private readonly PresetStore _store;
    private readonly Converter? _converter;
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private readonly Stopwatch _total = new();
    private StageMeter _meter = new();
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _undoTimer = new() { Interval = UndoTime };
    private Action? _undo;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainViewModel(SizeConfig config, PresetStore store, Converter? converter)
    {
        _store = store;
        Editor = new(config);
        ConfigError = config.Error;
        _converter = converter;
        Slots = store.Load().Select((p, i) => new SlotViewModel(i + 1, p)).ToArray();
        _undoTimer.Tick += (_, _) => HideUndo();
        _clock.Tick += async (_, _) =>
        {
            foreach (var job in Jobs) job.Tick();
            var meter = _meter;
            // Eigener Thread: Die des Thread-Pools warten unter Windows oft auf Ausgaben von FFmpeg.
            var shares = await Task.Factory.StartNew(meter.Sample, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (meter == _meter) ShowShares(shares);
        };
    }

    /// <summary>Name der App und, sobald die Prüfung fertig ist, die Kürzel der Hardware-Beschleunigung.</summary>
    public string WindowTitle { get; private set; } = "phr-fast-convert";

    public async Task DetectHardwareAsync()
    {
        var pretended = Environment.GetEnvironmentVariable("PHR_TEST_HARDWARE"); // nur für den Bedienungstest
        if (pretended is null && _converter is null) return;
        var hardware = pretended is not null ? Hardware.Parse(pretended) : await _converter!.DetectHardwareAsync();
        WindowTitle += $"  |  {hardware.Label}";
        Editor.Apply(hardware);
        Changed(nameof(WindowTitle));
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
    public bool ShowJobs => Open is null && Jobs.Count > 0;
    public bool ShowResult => !IsRunning;
    /// <summary>Außer der laufenden Datei gibt es weitere.</summary>
    public bool HasList => Jobs.Any(j => j.IsListed);
    public bool ShowHint => Open is null && Jobs.Count == 0;
    private const string EncodeName = "Encode: writing the new file";

    /// <summary>Wofür die Rechenzeit pro Bild gerade draufgeht.</summary>
    public IReadOnlyList<StageBar> Stages { get; } =
    [
        new("D", "Decode: reading the original", "#C99A66"),
        new("C", "Calculate: denoising, superscaling, scaling, sharpening", "#B96A66"),
        new("E", EncodeName, "#7FA67A"),
    ];

    private void ShowShares(StageShares? shares)
    {
        Stages[0].Show(shares?.Decode);
        Stages[1].Show(shares?.Calculate);
        Stages[2].Show(shares?.Encode);
    }

    private void ShowEncoder(string name)
    {
        Stages[2].Name = name.Length > 0 ? $"{EncodeName}, {name}" : EncodeName;
        Notice = name == Converter.CpuFallback ? "No suitable GPU encoder found, using the CPU." : "";
        Changed(nameof(Notice), nameof(HasNotice));
    }

    private void ShowSlowSuperscale()
    {
        Notice = $"{Notice} {Converter.SlowSuperscale}".Trim();
        Changed(nameof(Notice), nameof(HasNotice));
    }

    /// <summary>Hinweis unter dem Fortschritt.</summary>
    public string Notice { get; private set; } = "";
    public bool HasNotice => IsRunning && Notice.Length > 0;

    /// <summary>Die Datei, die gerade läuft, sonst null.</summary>
    private JobViewModel? Current => IsRunning ? Jobs.FirstOrDefault(j => j.State == JobState.Running) : null;

    private int Waiting => Jobs.Count(j => j.State == JobState.Waiting);
    public string Position => Current is { } job ? $"{Jobs.IndexOf(job) + 1}/{Jobs.Count}" : "";
    public string Title => Current?.FileName ?? "";
    /// <summary>Kurzfassung neben den Einstellungen, zum Beispiel „Interview.mov, 3 waiting“.</summary>
    public string RunningText => Waiting > 0 ? $"{Title}, {Waiting} waiting" : Title;
    public string Remaining => Current?.Remaining ?? "";
    public SourceSummary Original => Current?.Original ?? SourceSummary.Unknown;
    public string Times => Current?.Times ?? "";
    public double Progress => Current?.Progress ?? 0;
    /// <summary>Farbe des Presets. Ist sie so grau wie der Balken selbst, steht dort Blau.</summary>
    public string ProgressColor => Current?.Preset.Color is { } color
        && HexColor.UnderWhiteText(color) is var dark && !HexColor.IsClose(dark, "#454A4C") ? dark : "#3F6F82";
    public string Percent => Progress <= 0 ? "Preparing" : $"{(int)(Progress * 100)}%";

    /// <summary>Überschrift nach dem Ende, zum Beispiel „3 files done“ oder „3 done, 1 failed“.</summary>
    public string Result
    {
        get
        {
            int done = Jobs.Count(j => j.State == JobState.Done), failed = Jobs.Count(j => j.State == JobState.Failed);
            return failed == 0 ? $"{Files(done)} done" : done == 0 ? $"{Files(failed)} failed" : $"{done} done, {failed} failed";
        }
    }
    public string ResultTime => $"in {TimeEstimate.Text(_total.Elapsed)}";
    private static string Files(int count) => count == 1 ? "1 file" : $"{count} files";

    /// <summary>Fortschritt am Symbol in der Taskleiste. Rot bleibt es, bis die Fehler gesehen und geschlossen sind.</summary>
    public TaskbarItemProgressState TaskbarState => IsRunning ? Progress <= 0 ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal
        : Jobs.Any(j => j.State == JobState.Failed) ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
    public double TaskbarProgress => IsRunning ? Progress : 1;

    /// <summary>Statt des Balkens steht die Frage, ob wirklich abgebrochen werden soll.</summary>
    public bool IsAsking { get; private set; }
    public bool IsNotAsking => !IsAsking;
    public string Question => $"Stop {Title}{(Waiting > 0 ? $" and {Waiting} waiting" : "")}?";

    /// <summary>„Cancel“: hört sofort auf, wenn kaum etwas verloren geht, sonst kommt erst die Frage.</summary>
    public async Task CancelAsync()
    {
        if (Waiting == 0 && Current is { } job && job.Elapsed < WorthAsking) await StopAsync();
        else if (IsRunning) Ask(true);
    }

    public void KeepGoing() => Ask(false);

    private void Ask(bool asking)
    {
        IsAsking = asking;
        Changed(nameof(IsAsking), nameof(IsNotAsking), nameof(Question));
    }

    private void Job_Changed(object? sender, PropertyChangedEventArgs e) =>
        Changed(nameof(Original), nameof(Times), nameof(Remaining), nameof(Progress), nameof(Percent), nameof(TaskbarState), nameof(TaskbarProgress));

    /// <summary>Was sich gerade noch zurückholen lässt, zum Beispiel „Drone.mp4 removed“.</summary>
    public string UndoText { get; private set; } = "";
    public bool HasUndo => _undo is not null;

    private void OfferUndo(string text, Action undo)
    {
        (UndoText, _undo) = (text, undo);
        _undoTimer.Stop();
        _undoTimer.Start();
        Changed(nameof(UndoText), nameof(HasUndo));
    }

    private void HideUndo()
    {
        _undoTimer.Stop();
        _undo = null;
        Changed(nameof(HasUndo));
    }

    public void Undo()
    {
        var undo = _undo;
        HideUndo();
        undo?.Invoke();
    }

    /// <summary>Nimmt eine wartende Datei aus der Liste.</summary>
    public void Remove(JobViewModel job)
    {
        if (job.State != JobState.Waiting) return;
        var index = Jobs.IndexOf(job);
        Jobs.RemoveAt(index);
        Changed();
        OfferUndo($"{job.FileName} removed", () =>
        {
            Jobs.Insert(Math.Min(index, Jobs.Count), job);
            Run();
        });
    }

    public void Retry(JobViewModel job)
    {
        if (job.State != JobState.Failed) return;
        job.Retry(Slots[job.Slot - 1].Preset);
        Run();
    }

    /// <summary>Schließt das Ergebnis.</summary>
    public void CloseResult()
    {
        if (IsRunning) return;
        Jobs.Clear();
        Changed();
    }

    /// <summary>Öffnet oder schließt die Einstellungen. Nicht gespeicherte Änderungen verfallen, lassen sich aber kurz zurückholen.</summary>
    public void Toggle(SlotViewModel slot)
    {
        var next = Open == slot ? null : slot;
        if (Open is { } left && Editor.Draft != left.Preset)
        {
            var draft = Editor.Draft;
            OfferUndo($"Changes to {left.Label} not saved", () =>
            {
                if (Open != left) Toggle(left);
                Editor.Restore(draft);
            });
        }
        if (next is not null) Ask(false);
        if (Open is not null) Open.IsOpen = false;
        Open = next;
        if (Open is not null)
        {
            Open.IsOpen = true;
            Editor.Load(Open);
        }
        Point();
        Changed();
    }

    /// <summary>Der Pfeil zeigt auf das Quadrat, dessen Einstellungen oder Fortschritt unten stehen.</summary>
    private void Point()
    {
        foreach (var slot in Slots) slot.IsPointed = Open is null ? slot.IsBusy : slot == Open;
    }

    /// <summary>Zeigt, was beim Loslassen passiert. Ohne Text ist nichts mehr über einem Quadrat.</summary>
    public void ShowDrop(SlotViewModel target, string text)
    {
        foreach (var slot in Slots) (slot.DropText, slot.IsDimmed) = (slot == target ? text : "", slot != target && text.Length > 0);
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
            Editor.Error = "Preset not saved: " + e.Message;
            return;
        }
        slot.Preset = Editor.Draft;
        CloseSettings();
    }

    public void CloseSettings()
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
        Ask(false);
        Run();
    }

    private void Run()
    {
        if (!IsRunning && Jobs.Any(j => j.State == JobState.Waiting)) _work = RunAsync();
        Changed();
    }

    /// <summary>Bricht ab und wartet auf das Aufräumen. Was schon fertig oder fehlgeschlagen ist, bleibt in der Liste.</summary>
    public async Task StopAsync()
    {
        _cancel?.Cancel();
        await _work;
        if (IsRunning) return;
        foreach (var job in Jobs.Where(j => j.State is JobState.Waiting or JobState.Running).ToArray()) Jobs.Remove(job);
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
                ShowEncoder("");
                foreach (var slot in Slots) (slot.IsBusy, slot.Source) = (slot.Number == job.Slot, null);
                Point();
                Changed();
                try
                {
                    if (_converter is null) throw new ConversionException("FFmpeg is missing. ffmpeg.exe and ffprobe.exe belong in the folder “ffmpeg” next to the app.");
                    job.Finish(await _converter.ConvertAsync(job.Source, job.Slot, job.Preset, new Progress<double>(job.Report), cancel.Token, _meter,
                        info => _ui.InvokeAsync(() => { job.Describe(info); if (job.State == JobState.Running) Slots[job.Slot - 1].Source = info; }),
                        name => _ui.InvokeAsync(() => ShowEncoder(name)),
                        () => _ui.InvokeAsync(ShowSlowSuperscale)));
                }
                catch (Exception e) when (e is ConversionException or IOException or UnauthorizedAccessException or Win32Exception)
                {
                    job.Fail(e.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { _cancel = null; IsAsking = false; _clock.Stop(); _total.Stop(); foreach (var slot in Slots) (slot.IsBusy, slot.Source) = (false, null); Point(); }

        Changed();
    }
}
