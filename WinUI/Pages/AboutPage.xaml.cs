using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmenMon.Hardware.Bios;
using OmenMon.Library;
using OmenMon.PawnIo;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class AboutPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;

    public AboutPage() {
        InitializeComponent();
        VersionText.Text = $"Version {Config.AppVersion} · WinUI edition";
        PawnIoText.Text = PawnIoPort.IsInstalled
            ? $"PawnIO {PawnIoPort.InstalledVersion} installed · {(PawnIoPort.IsOpen ? "EC module loaded" : "EC module not loaded")}"
            : "PawnIO is not installed: fan readings and manual fan control are unavailable.";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync() {
        var rows = await hw.InvokeAsync(() => {
            var s = hw.Platform.System;
            var list = new List<(string, string)>();
            void Add(string name, Func<string> get) {
                try { list.Add((name, get())); } catch { list.Add((name, "—")); }
            }
            Add("Manufacturer", s.GetManufacturer);
            Add("Product", s.GetProduct);
            Add("Board version", s.GetVersion);
            Add("Born on", s.GetBornDate);
            Add("Thermal policy", () => s.GetSystemData().ThermalPolicy.ToString());
            Add("Default CPU PL4", () => $"{s.GetDefaultCpuPowerLimit4()} W");
            Add("GPU mode switch", () => s.GetSystemData().GpuModeSwitch.ToString());
            Add("Power adapter", () => s.GetAdapterStatus().ToString());
            Add("Power source", () => s.IsFullPower() ? "AC power" : "Battery");
            Add("Throttling", () => s.GetThrottling().ToString());
            Add("GPU power state", () => s.GetGpuDState(true).ToString());
            Add("Keyboard", () => s.GetKbdType().ToString());
            return list;
        });

        SystemGrid.Children.Clear();
        SystemGrid.RowDefinitions.Clear();
        for(int i = 0; i < rows.Count; i++) {
            SystemGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = rows[i].Item1, Style = (Style) Application.Current.Resources["Caption"] };
            var value = new TextBlock { Text = rows[i].Item2, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(name, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            SystemGrid.Children.Add(name);
            SystemGrid.Children.Add(value);
        }
    }

}
