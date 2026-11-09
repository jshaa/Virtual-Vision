using System.Windows;

namespace VirtualVision.Views;

/// <summary>Shows the terms of use and records whether they were accepted. Closing the window in any other way declines.</summary>
public partial class TermsWindow : Window
{
    /// <summary>Creates the window.</summary>
    /// <param name="terms">The terms text.</param>
    public TermsWindow(string terms)
    {
        InitializeComponent();
        TermsText.Text = terms;
    }

    private void ReadCheck_Changed(object sender, RoutedEventArgs e) => AcceptButton.IsEnabled = ReadCheck.IsChecked == true;

    private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
