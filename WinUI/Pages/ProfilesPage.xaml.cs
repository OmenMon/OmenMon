using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using OmenMon.Hardware.Bios;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class ProfilesPage : Page {

    private static readonly (string Glyph, string Label)[] Glyphs = {
        ("", "Controller"), ("", "Work"), ("", "Moon"), ("", "Lightning"),
        ("", "Sun"), ("", "Movie"), ("", "Music"), ("", "Home"), ("", "Snowflake")
    };
    private static readonly (BiosData.FanMode Mode, string Label)[] Modes = {
        (BiosData.FanMode.Default, "Default"), (BiosData.FanMode.Performance, "Performance"), (BiosData.FanMode.Cool, "Cool")
    };
    private static readonly (ProfileFans Fans, string Label)[] FanChoices = {
        (ProfileFans.Auto, "Automatic"), (ProfileFans.Max, "Maximum"), (ProfileFans.Program, "Fan program"), (ProfileFans.Constant, "Constant speed")
    };
    private static readonly (string? Level, string Label)[] GpuChoices = {
        (null, "Leave"), ("Minimum", "Base"), ("Medium", "Extra"), ("Maximum", "Extra + Dynamic Boost")
    };
    private static readonly (ProfileCpu Cpu, string Label)[] CpuChoices = {
        (ProfileCpu.Leave, "Leave"), (ProfileCpu.Performance, "Best performance"), (ProfileCpu.Balanced, "Balanced"),
        (ProfileCpu.Saver, "Saver (no turbo)"), (ProfileCpu.Lowest, "Lowest (capped, no turbo)")
    };
    private static readonly string[] DayLabels = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
    private static readonly DayOfWeek[] DayOrder = {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    };

    private readonly HardwareService hw = App.Current.Hardware;
    private ProfileService Profiles => hw.Profiles;
    private ProfileSettings Settings => Profiles.Settings;
    private bool loading;

    public ProfilesPage() {
        InitializeComponent();
        FileRun.Text = Profiles.FilePath;
        BuildAll();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) {
        Profiles.Changed += OnProfilesChanged;
        ShowStatus();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => Profiles.Changed -= OnProfilesChanged;

    private void OnProfilesChanged() => DispatcherQueue.TryEnqueueSafe(() => {
        ShowStatus();
        BuildQuick();
    });

    private void BuildAll() {
        loading = true;
        ScheduleSwitch.IsOn = Settings.ScheduleEnabled;
        var choices = Choices();
        DefaultPicker.ItemsSource = choices.Select(c => c.Label).ToList();
        DefaultPicker.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == (Settings.DefaultProfileId ?? ProfileService.NoSwitch)));
        loading = false;

        ShowStatus();
        BuildQuick();
        BuildRules();
        BuildProfiles();
    }

    private List<(string Id, string Label)> Choices() {
        var list = Settings.Profiles.Select(p => (p.Id, p.Name)).ToList();
        list.Add((ProfileService.NoSwitch, "Don't switch"));
        return list;
    }

    private void Save(bool reapply) {
        Profiles.Save();
        Profiles.EvaluateNow(reapply);
    }

#region Status and quick switch
    private void ShowStatus() {
        PowerProfile? active = Profiles.Active;
        ActiveGlyph.Glyph = active?.Glyph ?? "";
        ActiveName.Text = active != null ? active.Name : "No profile active";
        ActiveReason.Text = active != null
            ? $"{Profiles.ReasonText} · {ProfileService.Describe(active)}"
            : "Nothing is switched automatically right now. Turn on the schedule, start a game, or pick a profile below.";
        AutoButton.Visibility = Profiles.IsManual ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildQuick() {
        QuickGrid.Children.Clear();
        foreach(PowerProfile profile in Settings.Profiles) {
            bool isActive = Profiles.Active?.Id == profile.Id;
            var content = new Grid { ColumnSpacing = 12 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(new FontIcon { Glyph = profile.Glyph, FontSize = 22, VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = profile.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            text.Children.Add(new TextBlock {
                Text = ProfileService.Describe(profile), FontSize = 12, Opacity = 0.75,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            var button = new Button {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(14, 10, 14, 10)
            };
            if(isActive)
                button.Style = (Style) Application.Current.Resources["AccentButtonStyle"];
            string id = profile.Id;
            button.Click += (_, _) => Profiles.Choose(id);
            QuickGrid.Children.Add(button);
        }
    }

    private void OnAutomatic(object sender, RoutedEventArgs e) => Profiles.Choose(null);
#endregion

#region Schedule
    private void OnScheduleChanged(object sender, object e) {
        if(loading)
            return;
        Settings.ScheduleEnabled = ScheduleSwitch.IsOn;
        var choices = Choices();
        if(DefaultPicker.SelectedIndex >= 0 && DefaultPicker.SelectedIndex < choices.Count)
            Settings.DefaultProfileId = choices[DefaultPicker.SelectedIndex].Id;
        Save(false);
    }

    private void BuildRules() {
        RuleList.Children.Clear();
        foreach(ScheduleRule rule in Settings.Rules)
            RuleList.Children.Add(RuleRow(rule));
    }

    // Two lines: days with the on/off switch and delete, then the times and the profile
    private Border RuleRow(ScheduleRule rule) {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Place(FrameworkElement element, int row, int column, int span = 1) {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, span);
            grid.Children.Add(element);
        }

        // Line 1: days, then enabled and delete on the right
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var days = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for(int i = 0; i < 7; i++) {
            DayOfWeek day = DayOrder[i];
            var toggle = new ToggleButton { Content = DayLabels[i], IsChecked = rule.Days.Contains(day), MinWidth = 44 };
            toggle.Click += (_, _) => {
                if(toggle.IsChecked == true) {
                    if(!rule.Days.Contains(day))
                        rule.Days.Add(day);
                } else
                    rule.Days.Remove(day);
                Save(false);
            };
            days.Children.Add(toggle);
        }
        top.Children.Add(days);

        var enabled = new ToggleSwitch { IsOn = rule.Enabled, OnContent = "On", OffContent = "Off", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(enabled, "Rule enabled");
        enabled.Toggled += (_, _) => { rule.Enabled = enabled.IsOn; Save(false); };
        Grid.SetColumn(enabled, 1);
        top.Children.Add(enabled);

        var remove = new Button { Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(remove, "Remove rule");
        Grid.SetColumn(remove, 2);
        top.Children.Add(remove);
        Place(top, 0, 0, 3);

        // Line 2: from, until, profile
        TimePicker Time(string header, TimeSpan value, Action<TimeSpan> set) {
            var picker = new TimePicker {
                Header = header, ClockIdentifier = "24HourClock", MinuteIncrement = 5, Time = value,
                MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            picker.TimeChanged += (_, args) => { set(args.NewTime); Save(false); };
            return picker;
        }
        Place(Time("From", rule.Start, t => rule.Start = t), 1, 0);
        Place(Time("Until", rule.End, t => rule.End = t), 1, 1);

        var choices = Settings.Profiles.Select(p => (p.Id, p.Name)).ToList();
        var profile = new ComboBox {
            Header = "Profile", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices.Select(c => c.Name).ToList(),
            SelectedIndex = choices.FindIndex(c => c.Id == rule.ProfileId)
        };
        profile.SelectionChanged += (_, _) => {
            if(profile.SelectedIndex >= 0) {
                rule.ProfileId = choices[profile.SelectedIndex].Id;
                Save(false);
            }
        };
        Place(profile, 1, 2);

        var card = new Border {
            Background = (Microsoft.UI.Xaml.Media.Brush) Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 12, 16, 16),
            Child = grid
        };
        remove.Click += (_, _) => {
            Settings.Rules.Remove(rule);
            RuleList.Children.Remove(card);
            Save(false);
        };
        return card;
    }

    private void OnAddRule(object sender, RoutedEventArgs e) {
        var rule = new ScheduleRule {
            Days = { DayOfWeek.Saturday, DayOfWeek.Sunday },
            Start = new TimeSpan(10, 0, 0), End = new TimeSpan(22, 0, 0),
            ProfileId = Settings.Profiles.FirstOrDefault()?.Id ?? ""
        };
        Settings.Rules.Add(rule);
        RuleList.Children.Add(RuleRow(rule));
        Save(false);
    }
#endregion

#region Profile editor
    private void BuildProfiles() {
        ProfileList.Children.Clear();
        foreach(PowerProfile profile in Settings.Profiles)
            ProfileList.Children.Add(ProfileCard(profile));
    }

    private static ComboBox Picker(string header, IEnumerable<string> items, int selected) {
        var box = new ComboBox { Header = header, ItemsSource = items.ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectedIndex = Math.Max(0, selected);
        return box;
    }

    private FrameworkElement ProfileCard(PowerProfile p) {
        // Header: icon, name, delete
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var glyphText = new FontIcon { Glyph = p.Glyph, FontSize = 18 };
        var glyph = new DropDownButton { Content = glyphText, VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(10, 6, 8, 6) };
        ToolTipService.SetToolTip(glyph, "Icon");
        var glyphMenu = new MenuFlyout();
        foreach(var (g, label) in Glyphs) {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = g } };
            item.Click += (_, _) => { p.Glyph = g; glyphText.Glyph = g; Save(false); };
            glyphMenu.Items.Add(item);
        }
        glyph.Flyout = glyphMenu;
        header.Children.Add(glyph);

        var name = new TextBox { Header = "Name", Text = p.Name };
        name.LostFocus += (_, _) => {
            string value = name.Text.Trim();
            if(value.Length > 0 && value != p.Name) {
                p.Name = value;
                Save(false);
                RefreshPickers();
            }
        };
        Grid.SetColumn(name, 1);
        header.Children.Add(name);

        var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(delete, "Delete profile");
        delete.Click += async (_, _) => {
            var dialog = new ContentDialog {
                XamlRoot = XamlRoot,
                Title = $"Delete {p.Name}?",
                Content = "Schedule rules and games that use it will stop switching to it.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if(await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
            Settings.Profiles.Remove(p);
            Settings.Rules.RemoveAll(r => r.ProfileId == p.Id);
            Save(true);
            BuildAll();
        };
        Grid.SetColumn(delete, 2);
        header.Children.Add(delete);

        // Settings grid, three per row
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for(int i = 0; i < 3; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for(int i = 0; i < 3; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Place(FrameworkElement element, int row, int column) {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        var mode = Picker("Thermal mode", Modes.Select(m => m.Label), Array.FindIndex(Modes, m => m.Mode == p.ThermalMode));
        var fans = Picker("Fans", FanChoices.Select(f => f.Label), Array.FindIndex(FanChoices, f => f.Fans == p.Fans));
        var programs = Config.FanProgram.Keys.ToList();
        var program = Picker("Fan program", programs, programs.IndexOf(p.FanProgram ?? ""));
        if(programs.Count == 0)
            program.PlaceholderText = "No fan programs yet";
        NumberBox Level(string header, int value) => new() {
            Header = header, Value = value, Minimum = Config.FanLevelMin, Maximum = Config.FanLevelMax,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var cpu = Level("CPU fan (×100 rpm)", p.CpuLevel);
        var gpu = Level("GPU fan (×100 rpm)", p.GpuLevel);
        var levels = new Grid { ColumnSpacing = 8 };
        levels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        levels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(gpu, 1);
        levels.Children.Add(cpu);
        levels.Children.Add(gpu);

        var gpuPower = Picker("GPU power", GpuChoices.Select(g => g.Label), Array.FindIndex(GpuChoices, g => g.Level == p.GpuPower));
        var backlight = Picker("Keyboard light", new[] { "Leave", "On", "Off" }, p.Backlight == null ? 0 : p.Backlight.Value ? 1 : 2);
        var presets = Config.ColorPreset.Keys.ToList();
        var colors = Picker("Keyboard colours", presets.Prepend("Leave"), p.ColorPreset == null ? 0 : presets.IndexOf(p.ColorPreset) + 1);
        var refresh = Picker("Refresh rate", new[] {
            "Leave", $"High ({Config.PresetRefreshRateHigh} Hz)", $"Standard ({Config.PresetRefreshRateLow} Hz)" }, (int) p.Refresh);

        Place(mode, 0, 0);
        Place(fans, 0, 1);
        Place(program, 0, 2);
        Place(levels, 0, 2);
        Place(gpuPower, 1, 0);
        Place(backlight, 1, 1);
        Place(colors, 1, 2);
        var cpuPower = Picker("CPU power (Windows plan)", CpuChoices.Select(c => c.Label), Array.FindIndex(CpuChoices, c => c.Cpu == p.Cpu));
        ToolTipService.SetToolTip(cpuPower, "Sets the Windows power mode, turbo boost and maximum processor state. The previous values come back when no profile asks for a CPU level.");
        var cpuMax = new NumberBox {
            Header = "Max CPU speed (%)", Value = p.CpuMaxPercent, Minimum = PowerPlan.MinPercent, Maximum = 100, SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch
        };

        Place(refresh, 2, 0);
        Place(cpuPower, 2, 1);
        Place(cpuMax, 2, 2);

        void ShowFanExtras() {
            ProfileFans f = FanChoices[Math.Max(0, fans.SelectedIndex)].Fans;
            program.Visibility = f == ProfileFans.Program ? Visibility.Visible : Visibility.Collapsed;
            levels.Visibility = f == ProfileFans.Constant ? Visibility.Visible : Visibility.Collapsed;
            // A fan program brings its own thermal mode
            mode.IsEnabled = f != ProfileFans.Program;
            cpuMax.Visibility = CpuChoices[Math.Max(0, cpuPower.SelectedIndex)].Cpu == ProfileCpu.Lowest ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowFanExtras();

        void Commit() {
            p.ThermalMode = Modes[Math.Max(0, mode.SelectedIndex)].Mode;
            p.Fans = FanChoices[Math.Max(0, fans.SelectedIndex)].Fans;
            p.FanProgram = program.SelectedItem as string;
            if(!double.IsNaN(cpu.Value)) p.CpuLevel = (int) cpu.Value;
            if(!double.IsNaN(gpu.Value)) p.GpuLevel = (int) gpu.Value;
            p.GpuPower = GpuChoices[Math.Max(0, gpuPower.SelectedIndex)].Level;
            p.Backlight = backlight.SelectedIndex switch { 1 => true, 2 => false, _ => null };
            p.ColorPreset = colors.SelectedIndex > 0 ? presets[colors.SelectedIndex - 1] : null;
            p.Refresh = (ProfileRefresh) Math.Max(0, refresh.SelectedIndex);
            p.Cpu = CpuChoices[Math.Max(0, cpuPower.SelectedIndex)].Cpu;
            if(!double.IsNaN(cpuMax.Value)) p.CpuMaxPercent = Math.Clamp((int) cpuMax.Value, PowerPlan.MinPercent, 100);
            ShowFanExtras();
            // Re-apply straight away if this profile is the active one
            Save(Profiles.Active?.Id == p.Id);
            BuildQuick();
        }

        foreach(ComboBox box in new[] { mode, fans, program, gpuPower, backlight, colors, refresh, cpuPower })
            box.SelectionChanged += (_, _) => Commit();
        cpu.ValueChanged += (_, _) => Commit();
        gpu.ValueChanged += (_, _) => Commit();
        cpuMax.ValueChanged += (_, _) => Commit();

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(header);
        stack.Children.Add(grid);
        return new Border { Style = (Style) Application.Current.Resources["Card"], Child = stack };
    }

    private void OnAddProfile(object sender, RoutedEventArgs e) {
        string name = "New profile";
        for(int i = 2; Settings.Profiles.Any(p => p.Name == name); i++)
            name = $"New profile {i}";
        var profile = new PowerProfile { Name = name };
        Settings.Profiles.Add(profile);
        ProfileList.Children.Add(ProfileCard(profile));
        Save(false);
        RefreshPickers();
    }

    // Lists that show profile names
    private void RefreshPickers() {
        loading = true;
        var choices = Choices();
        DefaultPicker.ItemsSource = choices.Select(c => c.Label).ToList();
        DefaultPicker.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == (Settings.DefaultProfileId ?? ProfileService.NoSwitch)));
        loading = false;
        BuildQuick();
        BuildRules();
        ShowStatus();
    }
#endregion

}
