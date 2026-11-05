namespace VirtualVision.ViewModels
{
    /// <summary>Common surface for the Dashboard tab and every dynamically-created equipment tab, so MainWindow's TabControl can bind uniformly.</summary>
    public interface ITabViewModel
    {
        string Header { get; }
    }
}
