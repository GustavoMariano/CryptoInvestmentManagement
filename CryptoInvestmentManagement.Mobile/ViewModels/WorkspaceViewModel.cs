using CommunityToolkit.Mvvm.ComponentModel;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class WorkspaceViewModel : ObservableObject
{
    private readonly MobilePreferences _preferences;
    private readonly Destination _destination;
    public WorkspaceViewModel(MobilePreferences preferences, Destination destination)
    {
        _preferences = preferences;
        _destination = destination;
        _preferences.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    public string Title => _preferences.Text(_destination.Key);
    public string Intro => _preferences.Text(_destination.Key + "Intro");
    public string Icon => _destination.Icon;
    public string StateTitle => _preferences.Text(_destination.Key + "Empty");
    public string StateDetail => _preferences.Text(_destination.Key + "Detail");
    public string SectionTitle => _preferences.Text(_destination.Key + "Section");
    public string SectionDetail => _preferences.Text(_destination.Key + "SectionDetail");

}
