using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Profiles;

namespace Zonix.ViewModels;

/// <summary>One button in the profile switch.</summary>
public sealed class ProfileButton(Profile profile, ProfileService service) : ObservableObject
{
    public Profile Profile { get; } = profile;

    public string Name => Profile.Name;

    public bool IsActive
    {
        get => service.Active == Profile;
        set
        {
            if (value)
                service.Switch(Profile);
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IsActive));
    }
}

/// <summary>One remembered app in the profile editor.</summary>
public sealed record RememberedApp(string Key, string Name, string Choices);

/// <summary>The profile switch and its editor.</summary>
public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly ProfileService _service;

    public ProfilesViewModel(ProfileService service)
    {
        _service = service;
        _service.Changed += Refresh;
        Refresh();
    }

    public ObservableCollection<ProfileButton> Buttons { get; } = [];

    /// <summary>Apps the active profile remembers. Filled only while the editor is open.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RememberedApp> RememberedApps { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsEditorOpen { get; set; }

    [ObservableProperty]
    public partial string EditedName { get; set; } = "";

    [ObservableProperty]
    public partial string? NameProblem { get; private set; }

    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    public bool CanDelete => _service.Profiles.Count > 1;

    public string DeleteQuestion => $"Delete {_service.Active.Name} and everything it remembers?";

    partial void OnIsEditorOpenChanged(bool value)
    {
        if (!value)
            return;

        EditedName = _service.Active.Name;
        NameProblem = null;
        IsConfirmingDelete = false;
        Refresh();
    }

    [RelayCommand]
    private void Add()
    {
        _service.Add();
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void Rename()
    {
        NameProblem = _service.Rename(_service.Active, EditedName);
        if (NameProblem is null)
            IsEditorOpen = false;
    }

    [RelayCommand]
    private void Forget(string appKey) => _service.Forget(appKey);

    [RelayCommand]
    private void AskDelete() => IsConfirmingDelete = true;

    [RelayCommand]
    private void KeepProfile() => IsConfirmingDelete = false;

    [RelayCommand]
    private void Delete()
    {
        IsEditorOpen = false;
        _service.Delete(_service.Active);
    }

    private void Refresh()
    {
        if (!Buttons.Select(b => b.Profile).SequenceEqual(_service.Profiles))
        {
            Buttons.Clear();
            foreach (var profile in _service.Profiles)
                Buttons.Add(new ProfileButton(profile, _service));
        }

        foreach (var button in Buttons)
            button.Refresh();

        if (!IsEditorOpen)
            return;

        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(DeleteQuestion));
        RememberedApps = _service.Active.Rules
            .Select(rule => new RememberedApp(rule.Key, rule.Value.AppName, Describe(rule.Value)))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string Describe(AppRule rule)
    {
        var choices = new List<string>();
        if (rule.Device is { } device)
            choices.Add(device.Name);
        if (rule.Volume is { } volume)
            choices.Add($"volume {volume}");
        if (rule.IsMuted is { } isMuted)
            choices.Add(isMuted ? "muted" : "not muted");
        return choices.Count == 0 ? "Nothing yet" : string.Join(", ", choices);
    }
}
