using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using PhrFastConvert.Core;

namespace PhrFastConvert;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow()
    {
        InitializeComponent();
        _model = new(new PresetStore(PresetStore.DefaultPath), Converter.Locate(AppContext.BaseDirectory));
        DataContext = _model;
        // Auf kleinen Bildschirmen wird gescrollt, statt über den Rand hinauszuwachsen.
        MaxHeight = SystemParameters.WorkArea.Height;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        SizeChanged += (_, _) => KeepOnScreen();
        Closing += (_, e) =>
        {
            _model.SaveNow();
            if (_model.IsRunning && MessageBox.Show(this, "Es läuft noch eine Konvertierung. Abbrechen und beenden?", Title,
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

    private void Choice_Click(object sender, RoutedEventArgs e) => Item<Choice>(sender).Select();

    private void Save_Click(object sender, RoutedEventArgs e) => _model.CloseSettings();

    private void Hex_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();

    private void Hex_LostFocus(object sender, RoutedEventArgs e) => (((TextBox)sender).DataContext as SlotViewModel)?.ResetHexText();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var slot = Item<SlotViewModel>(sender);
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = $"Dateien für {slot.Preset.DisplayName} wählen",
            Filter = "Video, Audio und Bilder|*.mp4;*.mov;*.mkv;*.mxf;*.avi;*.m4v;*.webm;*.mts;*.m2ts;*.mpg;*.wmv;*.mp3;*.wav;*.flac;*.m4a;*.aac;*.aif;*.aiff;*.ogg;*.png;*.jpg;*.jpeg;*.tif;*.tiff;*.webp;*.bmp;*.gif|Alle Dateien|*.*",
        };
        if (dialog.ShowDialog(this) == true) _model.Add(slot, dialog.FileNames);
    }

    private void Preset_DragOver(object sender, DragEventArgs e)
    {
        var accepts = e.Data.GetDataPresent(DataFormats.FileDrop);
        Item<SlotViewModel>(sender).IsDropTarget = accepts;
        e.Effects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Preset_DragLeave(object sender, DragEventArgs e) => Item<SlotViewModel>(sender).IsDropTarget = false;

    private void Preset_Drop(object sender, DragEventArgs e)
    {
        var slot = Item<SlotViewModel>(sender);
        slot.IsDropTarget = false;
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
