using System.Windows;
using System.Windows.Media;

namespace PhrFastConvert;

public partial class App : Application
{
    private void Shade_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ((UIElement)sender).Clip = new RectangleGeometry(new Rect(e.NewSize), 28, 28);
}
