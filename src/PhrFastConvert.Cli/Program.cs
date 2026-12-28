using System.Text;
using PhrFastConvert.Cli;
using PhrFastConvert.Core;

Console.OutputEncoding = Encoding.UTF8;
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Erst FFmpeg beenden und die halbe Datei löschen, dann endet das Programm von selbst.
    e.Cancel = true;
    cancel.Cancel();
};
return await new CommandLine(
    new PresetStore(PresetStore.DefaultPath), Converter.Locate(AppContext.BaseDirectory),
    Console.Out, Console.Error, showProgress: !Console.IsErrorRedirected).RunAsync(args, cancel.Token);
