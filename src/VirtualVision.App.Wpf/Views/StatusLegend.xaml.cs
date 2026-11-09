using System.Windows.Controls;

namespace VirtualVision.Views;

/// <summary>
/// The legend of the three operation-test states with how many devices are in each. Its data context is the shell view
/// model, so every copy of the legend (device list, 2D view, 3D view) shows the same counts.
/// </summary>
public partial class StatusLegend : UserControl
{
    /// <summary>Creates the legend.</summary>
    public StatusLegend() => InitializeComponent();
}
