using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Toolbox.App.Views;

internal static class ThemeHelper
{
    public static Brush GetBrush(string resourceKey, Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(resourceKey, out var value) && value is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }

    public static SolidColorBrush CreateSolid(byte a, byte r, byte g, byte b) =>
        new(Color.FromArgb(a, r, g, b));

    public static FontFamily MonospaceFont => new("Cascadia Mono, Consolas, Courier New");

    public static FontFamily IconFont => new("Segoe Fluent Icons, Segoe MDL2 Assets");
}
