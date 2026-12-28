using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PhrFastConvert.Core;

namespace PhrFastConvert;

public partial class ColorPicker : UserControl
{
    public static readonly DependencyProperty HexProperty = DependencyProperty.Register(
        nameof(Hex), typeof(string), typeof(ColorPicker),
        new FrameworkPropertyMetadata("#454A4C", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorPicker)d).ReadHex()));

    // Farbton 0..360, Sättigung und Helligkeit 0..1. Der Farbton bleibt auch bei Grau erhalten.
    private double _hue, _saturation, _value;
    private bool _writing;

    public ColorPicker()
    {
        InitializeComponent();
        ReadHex();
    }

    public string Hex { get => (string)GetValue(HexProperty); set => SetValue(HexProperty, value); }

    private void ReadHex()
    {
        if (_writing || !HexColor.TryNormalize(Hex, out var hex)) return;
        var (r, g, b) = HexColor.ToRgb(hex);
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        if (range > 0)
        {
            var sector = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
            _hue = (sector * 60 + 360) % 360;
        }
        _saturation = max > 0 ? range / max : 0;
        _value = max / 255;
        ShowMarkers();
    }

    private void WriteHex()
    {
        var c = FromHsv(_hue, _saturation, _value);
        _writing = true;
        SetCurrentValue(HexProperty, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        _writing = false;
        ShowMarkers();
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        byte Channel(double n)
        {
            var k = (n + hue / 60) % 6;
            return (byte)Math.Round(255 * (value - value * saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }

    private void ShowMarkers()
    {
        HueFill.Fill = new SolidColorBrush(FromHsv(_hue, 1, 1));
        Canvas.SetLeft(AreaDot, _saturation * Area.ActualWidth - AreaDot.Width / 2);
        Canvas.SetTop(AreaDot, (1 - _value) * Area.ActualHeight - AreaDot.Height / 2);
        Canvas.SetTop(HueBar, _hue / 360 * Hue.ActualHeight - HueBar.Height / 2);
    }

    private void PickArea(MouseEventArgs e)
    {
        var p = e.GetPosition(Area);
        _saturation = Math.Clamp(p.X / Area.ActualWidth, 0, 1);
        _value = 1 - Math.Clamp(p.Y / Area.ActualHeight, 0, 1);
        WriteHex();
    }

    private void PickHue(MouseEventArgs e)
    {
        _hue = Math.Clamp(e.GetPosition(Hue).Y / Hue.ActualHeight, 0, 1) * 359.9;
        WriteHex();
    }

    private void Area_Down(object sender, MouseButtonEventArgs e) { Area.CaptureMouse(); PickArea(e); }
    private void Area_Move(object sender, MouseEventArgs e) { if (Area.IsMouseCaptured) PickArea(e); }
    private void Hue_Down(object sender, MouseButtonEventArgs e) { Hue.CaptureMouse(); PickHue(e); }
    private void Hue_Move(object sender, MouseEventArgs e) { if (Hue.IsMouseCaptured) PickHue(e); }
    private void Release(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();
    private void Layout_Changed(object sender, SizeChangedEventArgs e) => ShowMarkers();
}
