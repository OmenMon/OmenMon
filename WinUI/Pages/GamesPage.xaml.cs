using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class GamesPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;
    private GameSettings Settings => hw.Games.Settings;
    private bool loading;

    public GamesPage() {
        InitializeComponent();
        FileRun.Text = hw.Games.FilePath;
        LoadAll();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) {
        hw.Updated += OnUpdated;
        hw.Games.Changed += OnGamesChanged;
        if(hw.Last != null)
            ShowActive(hw.Last.GameName);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) {
        hw.Updated -= OnUpdated;
        hw.Games.Changed -= OnGamesChanged;
    }

    // Choices for a profile picker: (id, label); the game default is only offered per game
    private List<(string? Id, string Label)> ProfileChoices(bool perGame) {
        var list = new List<(string? Id, string Label)>();
        if(perGame) {
            string gaming = hw.Profiles.Find(hw.Profiles.Settings.GameProfileId)?.Name ?? "none";
            list.Add((null, $"Default ({gaming})"));
        }
        list.AddRange(hw.Profiles.Settings.Profiles.Select(p => ((string?) p.Id, p.Name)));
        list.Add((ProfileService.NoSwitch, "Don't switch"));
        return list;
    }

    private void OnUpdated(HardwareSnapshot s) => DispatcherQueue.TryEnqueueSafe(() => ShowActive(s.GameName));
    private void OnGamesChanged() => DispatcherQueue.TryEnqueueSafe(BuildSeen);

    private void ShowActive(string? game) {
        ActiveBar.IsOpen = game != null;
        if(game != null)
            ActiveBar.Message = $"{game} is running; the gaming profile is active until it closes.";
    }

    private void LoadAll() {
        loading = true;
        EnabledSwitch.IsOn = Settings.Enabled;
        PollPicker.SelectedItem = PollPicker.Items.Cast<ComboBoxItem>()
            .OrderBy(i => Math.Abs(int.Parse((string) i.Tag) - Settings.PollSeconds)).First();
        var choices = ProfileChoices(false);
        DefaultAction.ItemsSource = choices.Select(c => c.Label).ToList();
        DefaultAction.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == (hw.Profiles.Settings.GameProfileId ?? ProfileService.NoSwitch)));
        IgnoreBox.Text = string.Join(Environment.NewLine, Settings.Ignore);
        loading = false;

        BuildProfiles();
        BuildSeen();
        BuildFolders();
    }

    private void Save(bool recheck = true) {
        hw.Games.Save();
        if(recheck)
            hw.Games.CheckNow();
    }

    private void OnSettingsChanged(object sender, object e) {
        if(loading)
            return;
        Settings.Enabled = EnabledSwitch.IsOn;
        if(PollPicker.SelectedItem is ComboBoxItem poll)
            Settings.PollSeconds = int.Parse((string) poll.Tag);
        var choices = ProfileChoices(false);
        if(DefaultAction.SelectedIndex >= 0 && DefaultAction.SelectedIndex < choices.Count
            && hw.Profiles.Settings.GameProfileId != choices[DefaultAction.SelectedIndex].Id) {
            hw.Profiles.Settings.GameProfileId = choices[DefaultAction.SelectedIndex].Id;
            hw.Profiles.Save();
        }
        Save();
    }

#region Profiles
    private void BuildProfiles() {
        ProfileList.Children.Clear();
        foreach(GameProfile profile in Settings.Profiles)
            ProfileList.Children.Add(ProfileCard(profile));
    }

    private Border ProfileCard(GameProfile profile) {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBox { Header = "Game", Text = profile.Name, PlaceholderText = "Name" };
        var exe = new TextBox { Header = "Executable", Text = profile.Executable, PlaceholderText = "Game.exe" };
        var choices = ProfileChoices(true);
        var action = new ComboBox { Header = "Profile while running", ItemsSource = choices.Select(c => c.Label).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        action.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == profile.ProfileId));
        var enabled = new ToggleSwitch { IsOn = profile.Enabled, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(enabled, "Enabled");
        var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(remove, "Remove game");

        Grid.SetColumn(exe, 1);
        Grid.SetColumn(action, 2);
        Grid.SetColumn(enabled, 3);
        Grid.SetColumn(remove, 4);
        grid.Children.Add(name);
        grid.Children.Add(exe);
        grid.Children.Add(action);
        grid.Children.Add(enabled);
        grid.Children.Add(remove);

        void Commit() {
            profile.Name = name.Text.Trim();
            profile.Executable = exe.Text.Trim();
            if(profile.Executable.Length > 0 && !profile.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                profile.Executable += ".exe";
            if(action.SelectedIndex >= 0 && action.SelectedIndex < choices.Count)
                profile.ProfileId = choices[action.SelectedIndex].Id;
            profile.Enabled = enabled.IsOn;
            Save();
        }

        name.LostFocus += (_, _) => Commit();
        exe.LostFocus += (_, _) => { Commit(); exe.Text = profile.Executable; };
        action.SelectionChanged += (_, _) => Commit();
        enabled.Toggled += (_, _) => Commit();

        var card = new Border { Style = (Style) Application.Current.Resources["Card"], Padding = new Thickness(16), Child = grid };
        remove.Click += (_, _) => {
            Settings.Profiles.Remove(profile);
            ProfileList.Children.Remove(card);
            Save();
        };
        return card;
    }

    private void OnAddProfile(object sender, RoutedEventArgs e) => AddProfile("", "");

    private void AddProfile(string name, string exe) {
        var profile = new GameProfile { Name = name, Executable = exe };
        Settings.Profiles.Add(profile);
        ProfileList.Children.Add(ProfileCard(profile));
        Save(false);
    }
#endregion

#region Seen
    private void BuildSeen() {
        SeenList.Children.Clear();
        var seen = Settings.Seen.OrderByDescending(s => s.LastSeen).Take(10).ToList();
        SeenEmpty.Visibility = seen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach(SeenGame game in seen) {
            bool hasProfile = Settings.Profiles.Any(p => string.Equals(p.Executable, game.Executable, StringComparison.OrdinalIgnoreCase));
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new StackPanel {
                Children = {
                    new TextBlock { Text = Path.GetFileNameWithoutExtension(game.Executable), Style = (Style) Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    new TextBlock { Text = $"{game.Path} · last seen {game.LastSeen:g}", Style = (Style) Application.Current.Resources["Caption"], TextTrimming = TextTrimming.CharacterEllipsis }
                }
            });
            var add = new Button { Content = hasProfile ? "Added" : "Add to games", IsEnabled = !hasProfile, VerticalAlignment = VerticalAlignment.Center };
            add.Click += (_, _) => {
                AddProfile(Path.GetFileNameWithoutExtension(game.Executable), game.Executable);
                BuildSeen();
            };
            Grid.SetColumn(add, 1);
            grid.Children.Add(add);
            SeenList.Children.Add(new Border { Style = (Style) Application.Current.Resources["Card"], Padding = new Thickness(16, 10, 16, 10), Child = grid });
        }
    }
#endregion

#region Folders
    private void BuildFolders() {
        FolderList.Children.Clear();
        foreach(string folder in Settings.Folders.ToList()) {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if(!Directory.Exists(folder))
                text.Opacity = 0.5;
            grid.Children.Add(text);
            var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8) };
            ToolTipService.SetToolTip(remove, "Remove folder");
            remove.Click += (_, _) => {
                Settings.Folders.Remove(folder);
                BuildFolders();
                Save();
            };
            Grid.SetColumn(remove, 1);
            grid.Children.Add(remove);
            FolderList.Children.Add(grid);
        }
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e) {
        if(App.Current.Window == null)
            return;
        // The Windows App SDK picker also works when the app runs elevated
        var picker = new FolderPicker(App.Current.Window.AppWindow.Id);
        PickFolderResult? result = await picker.PickSingleFolderAsync();
        if(result?.Path is { Length: > 0 } path && !Settings.Folders.Contains(path, StringComparer.OrdinalIgnoreCase)) {
            Settings.Folders.Add(path);
            BuildFolders();
            Save();
        }
    }

    private void OnDetectFolders(object sender, RoutedEventArgs e) {
        GameSettings defaults = GameModeService.CreateDefaultsPublic();
        foreach(string folder in defaults.Folders)
            if(!Settings.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                Settings.Folders.Add(folder);
        BuildFolders();
        Save();
    }

    private void OnSaveIgnore(object sender, RoutedEventArgs e) {
        Settings.Ignore = IgnoreBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Save();
    }
#endregion

}
