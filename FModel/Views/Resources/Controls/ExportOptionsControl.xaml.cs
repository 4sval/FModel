using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace FModel.Views.Resources.Controls;

public partial class ExportOptionsControl
{
    public ExportOptionsControl()
    {
        InitializeComponent();
        PngCompressionSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnPngCompressionDrag), true);
        PngCompressionSlider.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler(OnPngCompressionDrag), true);
    }

    private void OnPngCompressionDrag(object sender, RoutedEventArgs e)
    {
        if (PngCompressionSlider.Value == 3 && e.OriginalSource is Thumb { ToolTip: ToolTip tooltip })
        {
            tooltip.Content = "3 (Recommended)";
        }
    }

    private void OnHyperlinkClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Hyperlink hyperlink)
            Process.Start(new ProcessStartInfo(hyperlink.NavigateUri.AbsoluteUri) { UseShellExecute = true });
    }
}
