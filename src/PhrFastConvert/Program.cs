using System.Runtime.InteropServices;
using System.Text;
using PhrFastConvert.Core;

namespace PhrFastConvert;

/// <summary>
/// Ohne Argumente öffnet sich das Fenster, mit Argumenten arbeitet das Programm als Kommandozeile.
/// Für Windows ist es ein Konsolenprogramm. Nur so warten cmd und PowerShell auf das Ende und bekommen Ausgabe und Rückgabewert.
/// Beim Doppelklick verhindert app.manifest das Konsolenfenster (ab Windows 11 24H2).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args) => args.Length == 0 ? RunWindow() : RunCommandLine(args);

    private static int RunWindow()
    {
        // Ältere Windows-Versionen legen beim Doppelklick doch eine Konsole an. Hier verschwindet sie wieder.
        // Beim Start aus einer Eingabeaufforderung überlebt das Fenster so auch deren Schließen.
        FreeConsole();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static int RunCommandLine(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Erst FFmpeg beenden und die halbe Datei löschen, dann endet das Programm von selbst.
            e.Cancel = true;
            cancel.Cancel();
        };
        var config = SizeConfig.Load(SizeConfig.DefaultPath);
        return new CommandLine(
            new PresetStore(PresetStore.DefaultPath, config), Converter.Locate(AppContext.BaseDirectory),
            Console.Out, Console.Error, showProgress: !Console.IsErrorRedirected, config.Error).RunAsync(args, cancel.Token).GetAwaiter().GetResult();
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();
}
