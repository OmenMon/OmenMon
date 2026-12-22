using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OmenMon.Hardware.Bios;
using OmenMon.Hardware.Platform;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class DashboardPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;
    private readonly List<(TextBlock Value, TextBlock Trend, CheckBox Use)> tiles = new();
    private bool loaded;
    private bool selectorFromHardware;
    private string? lastProgramMessage;

    public DashboardPage() {
        InitializeComponent();

        CpuLevel.Minimum = GpuLevel.Minimum = Config.FanLevelMin;
        CpuLevel.Maximum = GpuLevel.Maximum = Config.FanLevelMax;
        CpuLevel.Value = GpuLevel.Value = (Config.FanLevelMin + Config.FanLevelMax) / 2;

        ProgramPicker.ItemsSource = Config.FanProgram.Keys.ToList();
        if(!string.IsNullOrEmpty(Config.FanProgramDefault))
            ProgramPicker.SelectedItem = Config.FanProgramDefault;
        ThermalMode.SelectedIndex = 0;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) {
        hw.Updated += OnUpdated;
        hw.ProgramStatus += OnProgramStatus;
        hw.Power.Updated += OnPower;
        if(hw.Last != null)
            Show(hw.Last, true);
        if(hw.Power.Last != null)
            ShowPower(hw.Power.Last);
        hw.Post(() => hw.Publish(true));
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) {
        hw.Updated -= OnUpdated;
        hw.ProgramStatus -= OnProgramStatus;
        hw.Power.Updated -= OnPower;
    }

#region Power draw
    private void OnPower(PowerReading r) => DispatcherQueue.TryEnqueueSafe(() => ShowPower(r));

    private void ShowPower(PowerReading r) {
        PowerNow.Text = $"{r.Total:0.0} W";
        PowerSource.Text = r.Measured ? "Now · measured from battery" : "Now · estimate on AC";
        var parts = new List<string>();
        if(r.Cpu is double cpu) parts.Add($"CPU {cpu:0.0} W");
        if(r.Gpu is double gpu) parts.Add(gpu > 0 ? $"GPU {gpu:0.0} W" : "GPU asleep");
        parts.Add($"rest {r.Rest:0.0} W");
        if(r.Charging > 0) parts.Add($"charging {r.Charging:0.0} W");
        PowerParts.Text = string.Join(" · ", parts);
        ToolTipService.SetToolTip(PowerNow, r.Measured
            ? "Whole laptop, from the battery discharge rate."
            : "No sensor sees the AC adapter: CPU and GPU are measured, the rest of the system is what it drew last time on battery. Adapter losses are not included.");

        EnergySummary sum = hw.Power.Summary();
        ShowEnergy(EnergyHour, EnergyHourDetail, sum.Hour, TimeSpan.FromHours(1));
        ShowEnergy(EnergyDay, EnergyDayDetail, sum.Day, TimeSpan.FromDays(1));
        ShowEnergy(EnergyWeek, EnergyWeekDetail, sum.Week, TimeSpan.FromDays(7));
        ShowEnergy(EnergyMonth, EnergyMonthDetail, sum.Month, TimeSpan.FromDays(30));
    }

    private static void ShowEnergy(TextBlock value, TextBlock detail, EnergyTotal total, TimeSpan window) {
        value.Text = total.Wh >= 1000 ? $"{total.Wh / 1000:0.00} kWh" : $"{total.Wh:0} Wh";
        if(total.Tracked.TotalMinutes < 1) {
            detail.Text = "Not tracked yet";
            return;
        }
        double average = total.Wh / total.Tracked.TotalHours;
        string tracked = total.Tracked >= window * 0.98 ? "" : $" · tracked {Duration(total.Tracked)}";
        detail.Text = $"avg {average:0} W{tracked}";
    }

    private static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int) t.TotalDays} d {t.Hours} h"
        : t.TotalHours >= 1 ? $"{(int) t.TotalHours} h {t.Minutes} min"
        : $"{t.Minutes} min";
#endregion

    private void OnUpdated(HardwareSnapshot s) => DispatcherQueue.TryEnqueueSafe(() => Show(s, !loaded));

    private void OnProgramStatus(FanProgram.Severity severity, string message) {
        if(severity != FanProgram.Severity.Verbose)
            DispatcherQueue.TryEnqueueSafe(() => lastProgramMessage = message);
    }

    private void Show(HardwareSnapshot s, bool syncControls) {
        BuildTiles(s);

        Subtitle.Text = (hw.IsReady ? $"{hw.Platform.System.GetManufacturer()} {hw.Platform.System.GetProduct()} · " : "")
            + (s.FullPower ? "On AC power" : "On battery") + $" · updated {s.Time:HH:mm:ss}";

        MaxTemp.Text = $"{s.MaxTemperature}°C";
        MaxTemp.Foreground = TemperatureBrush(s.MaxTemperature);

        if(s.Fans.Length > 0) ShowFan(s.Fans[0], Fan0Speed, Fan0Rate, Fan0Level);
        if(s.Fans.Length > 1) ShowFan(s.Fans[1], Fan1Speed, Fan1Rate, Fan1Level);

        EcBar.IsOpen = !OmenMon.PawnIo.PawnIoPort.IsOpen && hw.IsReady;

        ControlState.Text = s.Control switch {
            FanControlState.Program => s.ProgramName ?? "Program",
            FanControlState.Max => "Maximum",
            FanControlState.Off => "Off",
            FanControlState.Constant => "Constant",
            _ => s.FanMode.ToString()
        };
        ControlDetail.Text = s.Control switch {
            FanControlState.Program => (s.ProgramAlternate ? "Battery program · " : "Fan program · ") + s.FanMode,
            FanControlState.Auto => "Automatic (BIOS)",
            _ => $"Thermal policy: {s.FanMode}"
        } + (s.Countdown > 0 ? $" · {s.Countdown}s" : "");

        GameBar.IsOpen = s.ProfileName != null;
        if(s.ProfileName != null) {
            GameBar.Title = $"{s.ProfileName} profile";
            GameBar.Message = s.ProfileReason;
        }

        if(lastProgramMessage != null && s.Control == FanControlState.Program)
            ApplyStatus.Text = lastProgramMessage;

        for(int i = 0; i < tiles.Count && i < s.Sensors.Count; i++) {
            SensorReading r = s.Sensors[i];
            tiles[i].Value.Text = r.Value > 0 ? $"{r.Value}°" : "–";
            tiles[i].Value.Foreground = TemperatureBrush(r.Value);
            tiles[i].Trend.Text = r.Trend switch {
                PlatformData.ValueTrend.Ascending => "",
                PlatformData.ValueTrend.Descending => "",
                _ => ""
            };
            if(syncControls)
                tiles[i].Use.IsChecked = r.Used;
        }

        if(syncControls) {
            selectorFromHardware = true;
            string tag = s.Control.ToString();
            ModeSelector.SelectedItem = ModeSelector.Items.FirstOrDefault(item => (string) item.Tag == tag);
            selectorFromHardware = false;
            ThermalMode.SelectedIndex = s.FanMode switch {
                BiosData.FanMode.Performance => 1,
                BiosData.FanMode.Cool => 2,
                _ => 0
            };
            if(s.ProgramName != null)
                ProgramPicker.SelectedItem = s.ProgramName;
            if(s.Fans.Length > 1 && s.Control == FanControlState.Constant) {
                CpuLevel.Value = Math.Clamp(s.Fans[0].Level, Config.FanLevelMin, Config.FanLevelMax);
                GpuLevel.Value = Math.Clamp(s.Fans[1].Level, Config.FanLevelMin, Config.FanLevelMax);
            }
            ShowPanel(tag);
            loaded = true;
        }
    }

    private static void ShowFan(FanReading fan, TextBlock speed, ProgressBar rate, TextBlock level) {
        speed.Text = $"{fan.Speed:N0} rpm";
        rate.Value = Math.Clamp(fan.Rate, 0, 100);
        level.Text = $"{fan.Rate}% · level {fan.Level}";
    }

    private void BuildTiles(HardwareSnapshot s) {
        if(tiles.Count == s.Sensors.Count)
            return;
        SensorGrid.Children.Clear();
        tiles.Clear();
        var names = Config.TemperatureSensor.Keys.ToList();

        for(int i = 0; i < s.Sensors.Count; i++) {
            string key = i < names.Count ? names[i] : s.Sensors[i].Name;
            string description = Config.Locale.Get("GuiTipTmp" + key).Split('\n')[0].Trim();
            if(description.StartsWith("GuiTipTmp"))
                description = Config.Locale.Get("GuiTipTmpUnknown");

            var value = new TextBlock { Style = (Style) Application.Current.Resources["BigFigure"], FontSize = 26, Text = "–" };
            var trend = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
            var use = new CheckBox { Content = key, MinWidth = 0, Padding = new Thickness(6, 0, 0, 0) };
            ToolTipService.SetToolTip(use, "Use for the hottest reading");
            int index = i;
            string sensor = key;
            use.Click += (_, _) => {
                bool flag = use.IsChecked == true;
                hw.Post(() => {
                    hw.Platform.TemperatureUse[index] = flag;
                    if(Config.TemperatureSensor.TryGetValue(sensor, out Config.TemperatureSensorData data)) {
                        data.Use = flag;
                        Config.TemperatureSensor[sensor] = data;
                        Config.Save();
                    }
                    hw.Publish(true);
                });
            };

            var tile = new Border {
                Background = (Brush) Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 8),
                Child = new StackPanel {
                    Spacing = 2,
                    Children = {
                        use,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { value, trend } },
                        new TextBlock { Text = description, Style = (Style) Application.Current.Resources["Caption"], TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            ToolTipService.SetToolTip(tile, description);
            SensorGrid.Children.Add(tile);
            tiles.Add((value, trend, use));
        }
    }

    private static Brush TemperatureBrush(int value) => (Brush) Application.Current.Resources[
        value >= 85 ? "TempHotBrush" : value >= 70 ? "TempWarmBrush" : value > 0 ? "TempCoolBrush" : "TextFillColorSecondaryBrush"];

    private void OnModeSelected(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) {
        if(sender.SelectedItem?.Tag is string tag) {
            ShowPanel(tag);
            if(!selectorFromHardware)
                ApplyStatus.Text = "";
        }
    }

    private void ShowPanel(string tag) {
        AutoPanel.Visibility = tag == "Auto" ? Visibility.Visible : Visibility.Collapsed;
        ProgramPanel.Visibility = tag == "Program" ? Visibility.Visible : Visibility.Collapsed;
        ConstantPanel.Visibility = tag == "Constant" ? Visibility.Visible : Visibility.Collapsed;
        MaxPanel.Visibility = tag == "Max" ? Visibility.Visible : Visibility.Collapsed;
        OffPanel.Visibility = tag == "Off" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLevelChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) {
        if(CpuLevelText == null || GpuLevelText == null)
            return;
        CpuLevelText.Text = CpuLevel.Value <= Config.FanLevelMin ? "Off" : $"{CpuLevel.Value * 100:N0} rpm";
        GpuLevelText.Text = GpuLevel.Value <= Config.FanLevelMin ? "Off" : $"{GpuLevel.Value * 100:N0} rpm";
    }

    private async void OnApply(object sender, RoutedEventArgs e) {
        string tag = ModeSelector.SelectedItem?.Tag as string ?? "Auto";
        ApplyButton.IsEnabled = false;
        ApplyStatus.Text = "Applying…";
        try {
            switch(tag) {
                case "Auto":
                    var mode = (string) ((RadioButton) ThermalMode.SelectedItem).Tag switch {
                        "Performance" => BiosData.FanMode.Performance,
                        "Cool" => BiosData.FanMode.Cool,
                        _ => BiosData.FanMode.Default
                    };
                    await hw.InvokeAsync(() => hw.SetAuto(mode));
                    ApplyStatus.Text = $"Automatic, {mode}";
                    break;
                case "Program":
                    if(ProgramPicker.SelectedItem is not string name) {
                        ApplyStatus.Text = "Choose a fan program first";
                        return;
                    }
                    bool ok = await hw.InvokeAsync(() => hw.RunProgram(name));
                    ApplyStatus.Text = ok ? $"Running {name}" : $"Could not start {name}";
                    break;
                case "Constant":
                    int cpu = (int) CpuLevel.Value, gpu = (int) GpuLevel.Value;
                    await hw.InvokeAsync(() => hw.SetConstant(cpu, gpu));
                    ApplyStatus.Text = "Constant speed set";
                    break;
                case "Max":
                    await hw.InvokeAsync(() => hw.SetMax(true));
                    ApplyStatus.Text = "Maximum speed";
                    break;
                case "Off":
                    await hw.InvokeAsync(() => hw.SetOff(true));
                    ApplyStatus.Text = "Fans off";
                    break;
            }
            if(hw.Profiles.IsActive)
                ApplyStatus.Text += $" · the {hw.Profiles.Active?.Name} profile switches the fans again when the game or schedule changes";
        } catch(Exception ex) {
            ApplyStatus.Text = "Failed: " + ex.Message;
        } finally {
            ApplyButton.IsEnabled = true;
        }
    }

}
