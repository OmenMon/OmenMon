using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class SettingsPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;
    private bool loading = true;

    public SettingsPage() {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync() {
        loading = true;

        var (startup, key) = await Task.Run(() => (Hw.TaskGet(Config.TaskId.Gui), Hw.TaskGet(Config.TaskId.Key)));
        StartupSwitch.IsOn = startup;
        KeySwitch.IsOn = key;
        KeyExpander.IsExpanded = key;

        AutoConfigSwitch.IsOn = Config.AutoConfig;
        KeyAction.SelectedIndex = Config.KeyToggleFanProgram ? 1 : Config.KeyCustomActionEnabled ? 2 : 0;
        KeyCycleAll.IsOn = Config.KeyToggleFanProgramCycleAll;
        KeyShowFirst.IsOn = Config.KeyToggleFanProgramShowGuiFirst;
        KeySilent.IsOn = Config.KeyToggleFanProgramSilent;
        KeyCmd.Text = Config.KeyCustomActionExecCmd;
        KeyArgs.Text = Config.KeyCustomActionExecArgs;
        KeyMinimized.IsChecked = Config.KeyCustomActionMinimized;

        DynamicIcon.IsOn = Config.GuiDynamicIcon;
        IconBackground.IsChecked = Config.GuiDynamicIconHasBackground;
        IconBackground.IsEnabled = Config.GuiDynamicIcon;
        StayOnTop.IsOn = Config.GuiStayOnTop;
        CloseExits.IsOn = Config.GuiCloseWindowExit;
        TipDuration.Value = Config.GuiTipDuration / 1000;

        MonitorInterval.Value = Config.UpdateMonitorInterval;
        IconInterval.Value = Config.UpdateIconInterval;
        ProgramInterval.Value = Config.UpdateProgramInterval;

        ConfigCard.Description = Path.Combine(AppContext.BaseDirectory, "OmenMon.xml");
        ShowKeyCards();
        loading = false;
    }

    private void ShowKeyCards() {
        int action = KeyAction.SelectedIndex;
        CycleCard.Visibility = ShowFirstCard.Visibility = SilentCard.Visibility =
            action == 1 ? Visibility.Visible : Visibility.Collapsed;
        CommandCard.Visibility = action == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Save() => hw.Post(Config.Save);

    private void OnChanged(object sender, object e) {
        if(loading)
            return;
        Config.AutoConfig = AutoConfigSwitch.IsOn;
        Config.KeyToggleFanProgram = KeyAction.SelectedIndex == 1;
        Config.KeyCustomActionEnabled = KeyAction.SelectedIndex == 2;
        Config.KeyToggleFanProgramCycleAll = KeyCycleAll.IsOn;
        Config.KeyToggleFanProgramShowGuiFirst = KeyShowFirst.IsOn;
        Config.KeyToggleFanProgramSilent = KeySilent.IsOn;
        Config.KeyCustomActionExecCmd = KeyCmd.Text.Trim();
        Config.KeyCustomActionExecArgs = KeyArgs.Text.Trim();
        Config.KeyCustomActionMinimized = KeyMinimized.IsChecked == true;

        if(Config.GuiStayOnTop != StayOnTop.IsOn) {
            Config.GuiStayOnTop = StayOnTop.IsOn;
            App.Current.Window?.SetStayOnTop(Config.GuiStayOnTop);
        }
        Config.GuiCloseWindowExit = CloseExits.IsOn;

        ShowKeyCards();
        Save();
    }

    private void OnNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs e) {
        if(loading || double.IsNaN(e.NewValue))
            return;
        if(sender == TipDuration) Config.GuiTipDuration = (int) e.NewValue * 1000;
        else if(sender == MonitorInterval) Config.UpdateMonitorInterval = (int) e.NewValue;
        else if(sender == IconInterval) Config.UpdateIconInterval = (int) e.NewValue;
        else if(sender == ProgramInterval) Config.UpdateProgramInterval = (int) e.NewValue;
        Save();
    }

    private void OnIconChanged(object sender, RoutedEventArgs e) {
        if(loading)
            return;
        Config.GuiDynamicIcon = DynamicIcon.IsOn;
        Config.GuiDynamicIconHasBackground = IconBackground.IsChecked == true;
        IconBackground.IsEnabled = Config.GuiDynamicIcon;
        App.Current.Tray.ApplyIconSetting();
        Save();
    }

    private async void OnStartupToggled(object sender, RoutedEventArgs e) {
        if(loading)
            return;
        bool on = StartupSwitch.IsOn;
        Config.AutoStartup = on;
        await Task.Run(() => Hw.TaskSet(Config.TaskId.Gui, on));
        Save();
    }

    private async void OnKeyToggled(object sender, RoutedEventArgs e) {
        if(loading)
            return;
        bool on = KeySwitch.IsOn;
        await Task.Run(() => Hw.TaskSet(Config.TaskId.Key, on));
        KeyExpander.IsExpanded = on;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ConfigCard.Description}\"") { UseShellExecute = true });

}
