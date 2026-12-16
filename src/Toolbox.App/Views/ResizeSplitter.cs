using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace Toolbox.App.Views;

internal sealed class ResizeSplitter : Grid
{
    public ResizeSplitter()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
