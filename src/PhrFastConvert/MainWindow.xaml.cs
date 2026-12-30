using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using PhrFastConvert.Core;

namespace PhrFastConvert;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow()
    {
        InitializeComponent();
        var config = SizeConfig.Load(SizeConfig.DefaultPath);
        _model = new(config, new PresetStore(PresetStore.DefaultPath, config), Converter.Locate(AppContext.BaseDirectory));
        DataContext = _model;
        // Auf kleinen Bildschirmen wird gescrollt, statt über den Rand hinauszuwachsen.
        MaxHeight = SystemParameters.WorkArea.Height;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        Loaded += async (_, _) => await _model.DetectHardwareAsync();
        SizeChanged += (_, _) => KeepOnScreen();
        Closing += (_, e) =>
        {
            if (_model.IsRunning && MessageBox.Show(this, "A conversion is still running. Cancel it and quit?", "phr-fast-convert",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                e.Cancel = true;
            else if (_model.IsRunning)
            {
                // Erst schließen, wenn FFmpeg beendet und die halbe Datei gelöscht ist.
                e.Cancel = true;
                _ = StopAndCloseAsync();
            }
        };
    }

    private async Task StopAndCloseAsync()
    {
        await _model.StopAsync();
        Close();
    }

    // Beim Aufklappen wächst das Fenster nach unten. Passt es nicht mehr, rückt es nach oben.
    private void KeepOnScreen()
    {
        var area = SystemParameters.WorkArea;
        if (Left >= area.Left && Left < area.Right && Top + ActualHeight > area.Bottom)
            Top = Math.Max(area.Top, area.Bottom - ActualHeight);
    }

    private static T Item<T>(object sender) => (T)((FrameworkElement)sender).DataContext;

    private void Preset_Click(object sender, RoutedEventArgs e) => _model.Toggle(Item<SlotViewModel>(sender));

    private void Save_Click(object sender, RoutedEventArgs e) => _model.SaveSettings();

    private void Hex_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();

    private void Hex_LostFocus(object sender, RoutedEventArgs e) => _model.Editor.ResetHexText();

    private void Preset_DragOver(object sender, DragEventArgs e)
    {
        var accepts = e.Data.GetDataPresent(DataFormats.FileDrop);
        var slot = Item<SlotViewModel>(sender);
        // Das Ereignis kommt laufend. Gezählt wird nur einmal.
        if (accepts && !slot.IsDropTarget) _model.ShowDrop(slot, DropText(e.Data.GetData(DataFormats.FileDrop) as string[] ?? []));
        e.Effects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Preset_DragLeave(object sender, DragEventArgs e) => _model.ShowDrop(Item<SlotViewModel>(sender), "");

    private static string DropText(string[] paths) =>
        paths.Any(Directory.Exists) ? "Convert files" : paths.Length == 1 ? "Convert 1 file" : $"Convert {paths.Length} files";

    private void Preset_Drop(object sender, DragEventArgs e)
    {
        var slot = Item<SlotViewModel>(sender);
        _model.ShowDrop(slot, "");
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            _model.Add(slot, paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p) : [p]));
    }

    private async void Stop_Click(object sender, RoutedEventArgs e) => await _model.StopAsync();

    private void UseDarkTitleBar()
    {
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
