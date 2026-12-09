// Ported from Unwrapped: src/Unwrapped.GUI/ViewModels/MainViewModel.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the gate-indicator surface (GateService, pending actions) is
// removed with the updater; the account flyout VM is the technician's sign-in
// (AccountViewModel over AuthSession); the policy nav accessor is replaced by
// an always-visible one so the rail XAML is the same.
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Models;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public BackgroundJobTracker JobTracker { get; }

    [ObservableProperty]
    private NavigationSection _currentSection = NavigationSection.Home;

    /// <summary>
    /// Nav-section visibility for the rail - <c>Visibility="{Binding Nav[Logs]}"</c>.
    /// Every section is visible in this phase; the indexer keeps the binding
    /// shape Unwrapped's enterprise policy fills in.
    /// </summary>
    public NavVisibilityAccessor Nav { get; } = new();

    /// <summary>Sidebar collapsed to icons only (toggle). The NavItem/NavLabel
    /// styles watch this to hide labels and center icons; session-scoped by
    /// design - every launch starts expanded.</summary>
    [ObservableProperty] private bool _isNavCollapsed;

    /// <summary>The title-bar account button and its flyout. Set by the composition root (null only before it runs).</summary>
    public AccountViewModel? AccountVm { get; set; }

    public MainViewModel(BackgroundJobTracker jobTracker, AccountViewModel? accountVm = null)
    {
        JobTracker = jobTracker;
        AccountVm = accountVm;
    }

    [RelayCommand]
    private void Navigate(NavigationSection section)
    {
        CurrentSection = section;
    }
}

/// <summary>Nav-section visibility for MainWindow: <c>Visibility="{Binding Nav[Catalog]}"</c>. Always visible in this phase.</summary>
public sealed class NavVisibilityAccessor
{
    public Visibility this[string section] => Visibility.Visible;
}
