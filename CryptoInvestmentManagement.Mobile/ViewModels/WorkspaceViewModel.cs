using CommunityToolkit.Mvvm.ComponentModel;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class WorkspaceViewModel : ObservableObject
{
    private readonly MobilePreferences _preferences;
    private readonly Destination _destination;
    private readonly PortfolioState? _portfolio;

    public WorkspaceViewModel(MobilePreferences preferences, Destination destination, PortfolioState portfolio)
    {
        _preferences = preferences;
        _destination = destination;
        _preferences.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
        if (destination == Destinations.Initial)
        {
            _portfolio = portfolio;
            _portfolio.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
        }
    }

    public string Title => _preferences.Text(_destination.Key);
    public string Intro => _preferences.Text(_destination.Key + "Intro");
    public string Icon => _destination.Icon;
    public bool IsLoading => _portfolio?.IsLoading == true;
    public bool HasError => _portfolio is { IsLoading: false, Snapshot: null };
    public bool ShowsStateIcon => !IsLoading;

    public string StateTitle => _preferences.Text(IsLoading ? "Loading" : HasError ? "StorageError" :
        HasPositions ? "PortfolioLoaded" : _destination.Key + "Empty");
    public string StateDetail => IsLoading ? "" : _preferences.Text(HasError ? "StorageErrorDetail" :
        HasPositions ? "PortfolioLoadedDetail" : _destination.Key + "Detail");
    public string SectionTitle => _preferences.Text(_destination.Key + "Section");
    public string SectionDetail => _preferences.Text(_destination.Key + "SectionDetail");

    private bool HasPositions => _portfolio?.Snapshot?.Summary.Positions.Count > 0;
}
