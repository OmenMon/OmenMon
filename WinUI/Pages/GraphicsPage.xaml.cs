using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmenMon.Hardware.Bios;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class GraphicsPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;
    private bool loading = true;

    public GraphicsPage() {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync() {
        loading = true;

        var state = await hw.InvokeAsync(() => {
            bool supported = hw.Platform.System.GetGpuModeSupport();
            BiosData.GpuMode mode = hw.Platform.System.GetGpuMode(true);
            BiosData.GpuPowerData power = hw.Platform.System.GetGpuPower(true);
            BiosData.GpuDState dstate = hw.Platform.System.GetGpuDState(true);
            return (supported, mode, power, dstate);
        });

        GpuMode.IsEnabled = state.supported;
        GpuMode.SelectedItem = state.mode == BiosData.GpuMode.Discrete ? GpuModeDiscrete : GpuModeHybrid;

        string level = state.power.CustomTgp != BiosData.GpuCustomTgp.On ? "Minimum"
            : state.power.Ppab == BiosData.GpuPpab.On ? "Maximum" : "Medium";
        GpuPower.SelectedItem = GpuPower.Items.Cast<RadioButton>().First(r => (string) r.Tag == level);
        GpuPowerDefault.SelectedItem = GpuPowerDefault.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string) i.Tag == Config.GpuPowerDefault);

        GpuSummary.Text = $"Mode {state.mode} · power state {state.dstate} · custom TGP {state.power.CustomTgp} · Dynamic Boost {state.power.Ppab}"
            + (state.supported ? "" : " · mode switching not supported");

        RefreshHigh.Value = Config.PresetRefreshRateHigh;
        RefreshLow.Value = Config.PresetRefreshRateLow;
        ShowRefresh();

        MuxSwitch.IsOn = await Task.Run(() => Hw.TaskGet(Config.TaskId.Mux));
        loading = false;
    }

    private void ShowRefresh() {
        try {
            RefreshNow.Text = $"Current refresh rate: {Os.GetRefreshRate()} Hz";
        } catch {
            RefreshNow.Text = "";
        }
    }

    private void OnGpuModeChanged(object sender, SelectionChangedEventArgs e) {
        if(loading || GpuMode.SelectedItem == null)
            return;
        bool discrete = ReferenceEquals(GpuMode.SelectedItem, GpuModeDiscrete);
        hw.Post(() => {
            BiosData.GpuMode ask = discrete ? BiosData.GpuMode.Discrete
                : hw.Platform.System.GetSystemData().GpuModeSwitch.HasFlag(BiosData.SysGpuModeSwitch.Supported8)
                    ? BiosData.GpuMode.Optimus : BiosData.GpuMode.Hybrid;
            if(ask == hw.Platform.System.GetGpuMode(true))
                return;
            hw.Platform.System.SetGpuMode(ask);
            DispatcherQueue.TryEnqueueSafe(() => RebootBar.IsOpen = true);
        });
    }

    private async void OnRestart(object sender, RoutedEventArgs e) {
        var dialog = new ContentDialog {
            XamlRoot = XamlRoot,
            Title = "Restart now?",
            Content = "Save your work first. Windows will restart right away.",
            PrimaryButtonText = "Restart",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Close
        };
        if(await dialog.ShowAsync() == ContentDialogResult.Primary)
            Os.RestartSystem();
    }

    private void OnGpuPowerChanged(object sender, SelectionChangedEventArgs e) {
        if(loading || GpuPower.SelectedItem is not RadioButton { Tag: string tag })
            return;
        var level = Enum.Parse<BiosData.GpuPowerLevel>(tag);
        hw.Post(() => hw.Platform.System.SetGpuPower(new BiosData.GpuPowerData(level)));
    }

    private void OnGpuPowerDefaultChanged(object sender, SelectionChangedEventArgs e) {
        if(loading || GpuPowerDefault.SelectedItem is not ComboBoxItem { Tag: string tag })
            return;
        Config.GpuPowerDefault = tag;
        hw.Post(Config.Save);
    }

    private void SetRefresh(NumberBox box, bool high) {
        if(double.IsNaN(box.Value))
            return;
        int rate = (int) box.Value;
        if(high) Config.PresetRefreshRateHigh = rate; else Config.PresetRefreshRateLow = rate;
        hw.Post(Config.Save);
        try {
            Os.SetRefreshRate(rate);
            DisplayStatus.Text = "";
        } catch(Exception ex) {
            DisplayStatus.Text = $"Could not switch to {rate} Hz: {ex.Message}";
        }
        ShowRefresh();
    }

    private void OnRefreshHigh(object sender, RoutedEventArgs e) => SetRefresh(RefreshHigh, true);
    private void OnRefreshLow(object sender, RoutedEventArgs e) => SetRefresh(RefreshLow, false);

    private void OnDisplayOff(object sender, RoutedEventArgs e) => Os.SetDisplayOff();

    private void OnReloadColor(object sender, RoutedEventArgs e) {
        Os.ReloadColorSettings();
        DisplayStatus.Text = "Colour profile reloaded";
    }

    private async void OnMuxToggled(object sender, RoutedEventArgs e) {
        if(loading)
            return;
        bool on = MuxSwitch.IsOn;
        await Task.Run(() => Hw.TaskSet(Config.TaskId.Mux, on));
    }

}
