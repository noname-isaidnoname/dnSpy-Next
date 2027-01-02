namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Refreshes cached localized strings on the shell view model after a UI culture change.</summary>
    public void RefreshCultureDependentStrings()
    {
        RefreshToolWindowLocalization();
        OnPropertyChanged(nameof(DockHeaderTitle));
        OnPropertyChanged(nameof(FullScreenButtonToolTip));
    }
}
