using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OmenMon.Hardware.Bios;
using OmenMon.Hardware.Platform;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI.Pages;

public sealed partial class ProgramsPage : Page {

    private const string None = "(none)";

    private readonly HardwareService hw = App.Current.Hardware;
    private readonly List<(NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row)> rows = new();
    private string? editing;
    private bool loadingDefaults;

    // Curve editor state
    private const double YMax = 60, PadLeft = 40, PadRight = 12, PadTop = 26, PadBottom = 22;
    private enum Target { Both, Cpu, Gpu }
    private Target target = Target.Both;
    private (NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row)? drag;
    private double liveTemperature = -1;

    public ProgramsPage() {
        InitializeComponent();
        SmoothSwitch.IsOn = Config.FanProgramSmooth;
        EditBoth.IsChecked = true;
        RefreshList(Config.FanProgram.Keys.FirstOrDefault());
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) {
        hw.Updated += OnHardwareUpdated;
        if(hw.Last != null)
            liveTemperature = hw.Last.MaxTemperature;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => hw.Updated -= OnHardwareUpdated;

    private void OnHardwareUpdated(HardwareSnapshot s) => DispatcherQueue.TryEnqueueSafe(() => {
        liveTemperature = s.MaxTemperature;
        if(drag == null)
            DrawChart();
    });

    private void RefreshList(string? select) {
        ProgramList.ItemsSource = Config.FanProgram.Keys.ToList();
        ProgramList.SelectedItem = select;
        DeleteButton.IsEnabled = Config.FanProgram.Count > 0;

        loadingDefaults = true;
        var choices = new List<string> { None };
        choices.AddRange(Config.FanProgram.Keys);
        DefaultProgram.ItemsSource = choices;
        BatteryProgram.ItemsSource = choices.ToList();
        DefaultProgram.SelectedItem = Config.FanProgram.ContainsKey(Config.FanProgramDefault ?? "") ? Config.FanProgramDefault : None;
        BatteryProgram.SelectedItem = Config.FanProgram.ContainsKey(Config.FanProgramDefaultAlt ?? "") ? Config.FanProgramDefaultAlt : None;
        loadingDefaults = false;

        Editor.Visibility = Config.FanProgram.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = Config.FanProgram.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnDefaultsChanged(object sender, SelectionChangedEventArgs e) {
        if(loadingDefaults)
            return;
        string? ac = DefaultProgram.SelectedItem as string;
        string? battery = BatteryProgram.SelectedItem as string;
        Config.FanProgramDefault = ac == None ? "" : ac;
        Config.FanProgramDefaultAlt = battery == None ? "" : battery;
        hw.Post(Config.Save);
    }

    private void OnProgramSelected(object sender, SelectionChangedEventArgs e) {
        if(ProgramList.SelectedItem is string name && Config.FanProgram.TryGetValue(name, out FanProgramData? data))
            Load(data);
    }

    private void Load(FanProgramData data) {
        editing = data.Name;
        ProgramName.Text = data.Name;
        ProgramMode.SelectedItem = data.FanMode switch {
            BiosData.FanMode.Performance => "Performance",
            BiosData.FanMode.Cool => "Cool",
            _ => "Default"
        };
        ProgramGpu.SelectedIndex = (int) data.GpuPower;

        LevelRows.Children.Clear();
        rows.Clear();
        foreach(var (temperature, levels) in data.Level)
            AddRow(temperature, levels[0], levels.Length > 1 ? levels[1] : levels[0]);
        DrawChart();
        SaveStatus.Text = "";
    }

    private (NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row) AddRow(int temperature, int cpu, int gpu) {
        var grid = new Grid { ColumnSpacing = 12 };
        for(int i = 0; i < 3; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

        NumberBox Box(int value, int max, int column) {
            var box = new NumberBox {
                Value = value, Minimum = 0, Maximum = max, SmallChange = 1, LargeChange = 5,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            box.ValueChanged += (_, _) => DrawChart();
            Grid.SetColumn(box, column);
            grid.Children.Add(box);
            return box;
        }

        NumberBox temp = Box(temperature, 100, 0);
        NumberBox cpuBox = Box(cpu, (int) YMax, 1);
        NumberBox gpuBox = Box(gpu, (int) YMax, 2);

        var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8) };
        ToolTipService.SetToolTip(remove, "Remove step");
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);

        var entry = (temp, cpuBox, gpuBox, grid);
        remove.Click += (_, _) => RemoveRow(entry);

        rows.Add(entry);
        LevelRows.Children.Add(grid);
        return entry;
    }

    private void RemoveRow((NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row) entry) {
        if(rows.Count <= 1)
            return;
        rows.Remove(entry);
        LevelRows.Children.Remove(entry.Row);
        DrawChart();
    }

    private void OnAddLevel(object sender, RoutedEventArgs e) {
        var last = rows.LastOrDefault();
        int temp = last.Temp != null ? Math.Min(100, (int) last.Temp.Value + 5) : 40;
        int cpu = last.Cpu != null ? Math.Min((int) YMax, (int) last.Cpu.Value + 3) : 25;
        int gpu = last.Gpu != null ? Math.Min((int) YMax, (int) last.Gpu.Value + 3) : 25;
        AddRow(temp, cpu, gpu);
        DrawChart();
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

    private void OnSmoothToggled(object sender, RoutedEventArgs e) {
        if(Config.FanProgramSmooth == SmoothSwitch.IsOn)
            return;
        Config.FanProgramSmooth = SmoothSwitch.IsOn;
        hw.Post(Config.Save);
        DrawChart();
    }

    private void OnEditTargetChanged(object sender, RoutedEventArgs e) {
        if(EditCpu == null || EditGpu == null)
            return;
        target = EditCpu.IsChecked == true ? Target.Cpu : EditGpu.IsChecked == true ? Target.Gpu : Target.Both;
        DrawChart();
    }

#region Curve geometry
    private double ChartWidth => Chart.ActualWidth;
    private double ChartHeight => Chart.ActualHeight;
    private double X(double t) => PadLeft + t / 100 * (ChartWidth - PadLeft - PadRight);
    private double Y(double l) => ChartHeight - PadBottom - l / YMax * (ChartHeight - PadTop - PadBottom);
    private double InvX(double x) => (x - PadLeft) / (ChartWidth - PadLeft - PadRight) * 100;
    private double InvY(double y) => (ChartHeight - PadBottom - y) / (ChartHeight - PadTop - PadBottom) * YMax;

    private static double Safe(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, YMax);

    // Points sorted by temperature: (temperature, cpu, gpu)
    private List<(double T, double C, double G)> Points() => rows
        .Where(r => !double.IsNaN(r.Temp.Value))
        .OrderBy(r => r.Temp.Value)
        .Select(r => (r.Temp.Value, Safe(r.Cpu.Value), Safe(r.Gpu.Value)))
        .ToList();

    // Fan level at a temperature, the same way the fan program works it out
    private static double LevelAt(List<(double T, double C, double G)> points, double t, bool gpu, bool smooth) {
        if(points.Count == 0)
            return 0;
        int i = points.FindLastIndex(p => p.T <= t);
        if(i < 0)
            i = 0;
        double low = gpu ? points[i].G : points[i].C;
        if(!smooth || i + 1 >= points.Count || t <= points[i].T)
            return low;
        double high = gpu ? points[i + 1].G : points[i + 1].C;
        if(low == 0 || high == 0)
            return low;
        return Math.Round(low + (high - low) * (t - points[i].T) / (points[i + 1].T - points[i].T));
    }

    private bool Edits(bool gpu) => target == Target.Both || (gpu ? target == Target.Gpu : target == Target.Cpu);
#endregion

    private void DrawChart() {
        Chart.Children.Clear();
        double width = ChartWidth, height = ChartHeight;
        if(width <= 0 || height <= 0)
            return;

        var gridBrush = (Brush) Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        var caption = (Brush) Application.Current.Resources["TextFillColorTertiaryBrush"];
        var cpuBrush = (Brush) Application.Current.Resources["AccentFillColorDefaultBrush"];
        var gpuBrush = (Brush) Application.Current.Resources["TempWarmBrush"];
        var hotBrush = (Brush) Application.Current.Resources["TempHotBrush"];

        void Label(string text, double left, double top) {
            var label = new TextBlock { Text = text, FontSize = 10, Foreground = caption };
            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, top);
            Chart.Children.Add(label);
        }

        for(int t = 0; t <= 100; t += 10) {
            Chart.Children.Add(new Line { X1 = X(t), X2 = X(t), Y1 = Y(0), Y2 = Y(YMax), Stroke = gridBrush, StrokeThickness = t % 20 == 0 ? 1 : 0.5 });
            if(t % 20 == 0)
                Label($"{t}°C", X(t) - 10, height - 16);
        }
        for(int l = 0; l <= YMax; l += 10) {
            Chart.Children.Add(new Line { X1 = X(0), X2 = X(100), Y1 = Y(l), Y2 = Y(l), Stroke = gridBrush, StrokeThickness = 1 });
            Label(l == 0 ? "off" : $"{l * 100}", 0, Y(l) - 7);
        }

        // Live temperature
        if(liveTemperature >= 0) {
            Chart.Children.Add(new Line {
                X1 = X(liveTemperature), X2 = X(liveTemperature), Y1 = Y(0), Y2 = Y(YMax),
                Stroke = hotBrush, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 }
            });
            Label($"{liveTemperature:0}°", X(liveTemperature) + 3, Y(YMax) - 14);
        }

        var points = Points();
        if(points.Count == 0)
            return;
        bool smooth = SmoothSwitch.IsOn;

        void Curve(bool gpu, Brush brush) {
            bool active = Edits(gpu);
            var line = new Polyline { Stroke = brush, StrokeThickness = active ? 2.5 : 1.5, Opacity = active ? 1 : 0.45 };
            double previous = double.NaN;
            for(int t = 0; t <= 100; t++) {
                double level = LevelAt(points, t, gpu, smooth);
                // Vertical edge for a step
                if(!double.IsNaN(previous) && previous != level && (!smooth || previous == 0 || level == 0))
                    line.Points.Add(new Windows.Foundation.Point(X(t), Y(previous)));
                line.Points.Add(new Windows.Foundation.Point(X(t), Y(level)));
                previous = level;
            }
            Chart.Children.Add(line);

            foreach(var p in points) {
                double level = gpu ? p.G : p.C;
                double size = active ? 12 : 7;
                var dot = new Microsoft.UI.Xaml.Shapes.Ellipse {
                    Width = size, Height = size, Fill = brush, Opacity = active ? 1 : 0.45,
                    Stroke = (Brush) Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    StrokeThickness = active ? 2 : 0, IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, X(p.T) - size / 2);
                Canvas.SetTop(dot, Y(level) - size / 2);
                Chart.Children.Add(dot);
            }
        }

        // The curve being edited goes on top
        if(target == Target.Gpu) {
            Curve(false, cpuBrush);
            Curve(true, gpuBrush);
        } else {
            Curve(true, gpuBrush);
            Curve(false, cpuBrush);
        }
    }

#region Curve editing
    private (NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row)? HitTest(Windows.Foundation.Point pos) {
        (NumberBox, NumberBox, NumberBox, Grid)? best = null;
        double bestDistance = 14;
        foreach(var row in rows) {
            if(double.IsNaN(row.Temp.Value))
                continue;
            foreach(bool gpu in new[] { false, true }) {
                if(!Edits(gpu))
                    continue;
                double level = Safe(gpu ? row.Gpu.Value : row.Cpu.Value);
                double distance = Math.Sqrt(Math.Pow(X(row.Temp.Value) - pos.X, 2) + Math.Pow(Y(level) - pos.Y, 2));
                if(distance < bestDistance) {
                    bestDistance = distance;
                    best = row;
                }
            }
        }
        return best;
    }

    // Fans can't spin slower than the minimum level: lower values snap to off or the minimum
    private static int SnapLevel(double y) {
        int level = (int) Math.Round(Math.Clamp(y, 0, YMax));
        if(level > 0 && level < Config.FanLevelMin)
            level = level < Config.FanLevelMin / 2 ? 0 : Config.FanLevelMin;
        return level;
    }

    private void SetLevel((NumberBox Temp, NumberBox Cpu, NumberBox Gpu, Grid Row) row, int level) {
        if(Edits(false)) row.Cpu.Value = level;
        if(Edits(true)) row.Gpu.Value = level;
    }

    private void OnChartPressed(object sender, PointerRoutedEventArgs e) {
        var point = e.GetCurrentPoint(Chart);
        var hit = HitTest(point.Position);

        if(point.Properties.IsRightButtonPressed) {
            // The 0°C point must stay so the program covers every temperature
            if(hit is { } row && row.Temp.Value > 0)
                RemoveRow(row);
            e.Handled = true;
            return;
        }

        if(hit == null) {
            int t = (int) Math.Round(Math.Clamp(InvX(point.Position.X), 1, 100));
            if(rows.Any(r => r.Temp.Value == t))
                return;
            var points = Points();
            bool smooth = SmoothSwitch.IsOn;
            int level = SnapLevel(InvY(point.Position.Y));
            hit = AddRow(t,
                Edits(false) ? level : (int) LevelAt(points, t, false, smooth),
                Edits(true) ? level : (int) LevelAt(points, t, true, smooth));
        }

        drag = hit;
        Chart.CapturePointer(e.Pointer);
        DrawChart();
        e.Handled = true;
    }

    private void OnChartMoved(object sender, PointerRoutedEventArgs e) {
        var pos = e.GetCurrentPoint(Chart).Position;

        if(drag is { } row) {
            if(row.Temp.Value > 0) {
                int t = (int) Math.Round(Math.Clamp(InvX(pos.X), 1, 100));
                if(!rows.Any(r => r != row && r.Temp.Value == t))
                    row.Temp.Value = t;
            }
            SetLevel(row, SnapLevel(InvY(pos.Y)));
            ShowHover(row.Temp.Value);
            return;
        }

        ShowHover(Math.Clamp(Math.Round(InvX(pos.X)), 0, 100));
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(
            HitTest(pos) != null ? Microsoft.UI.Input.InputSystemCursorShape.SizeAll : Microsoft.UI.Input.InputSystemCursorShape.Cross);
    }

    private void OnChartReleased(object sender, PointerRoutedEventArgs e) {
        if(drag == null)
            return;
        drag = null;
        Chart.ReleasePointerCaptures();
        DrawChart();
    }

    private void OnChartExited(object sender, PointerRoutedEventArgs e) {
        if(drag == null) {
            HoverText.Text = "";
            ProtectedCursor = null;
        }
    }

    private void ShowHover(double t) {
        var points = Points();
        bool smooth = SmoothSwitch.IsOn;
        string Rpm(double level) => level == 0 ? "off" : $"{level * 100:0} rpm";
        HoverText.Text = $"{t:0}°C   CPU fan {Rpm(LevelAt(points, t, false, smooth))}   GPU fan {Rpm(LevelAt(points, t, true, smooth))}";
    }
#endregion

    private FanProgramData? Collect(out string? error) {
        error = null;
        string name = ProgramName.Text.Trim();
        if(name.Length == 0) {
            error = "Give the program a name";
            return null;
        }
        if(name != editing && Config.FanProgram.ContainsKey(name)) {
            error = $"A program called {name} already exists";
            return null;
        }

        var levels = new SortedDictionary<byte, byte[]>();
        foreach(var row in rows) {
            if(double.IsNaN(row.Temp.Value) || double.IsNaN(row.Cpu.Value) || double.IsNaN(row.Gpu.Value)) {
                error = "Every step needs a temperature and two levels";
                return null;
            }
            byte temperature = (byte) Math.Clamp(row.Temp.Value, 0, 100);
            if(levels.ContainsKey(temperature)) {
                error = $"{temperature}°C is listed twice";
                return null;
            }
            levels[temperature] = new[] { (byte) Math.Clamp(row.Cpu.Value, 0, 60), (byte) Math.Clamp(row.Gpu.Value, 0, 60) };
        }
        // The program needs a level that covers the lowest temperatures
        if(!levels.ContainsKey(0)) {
            byte[] first = levels.Count > 0 ? levels.First().Value : new byte[] { 0, 0 };
            levels[0] = new[] { first[0], first[1] };
        }

        var mode = (ProgramMode.SelectedItem as string) switch {
            "Performance" => BiosData.FanMode.Performance,
            "Cool" => BiosData.FanMode.Cool,
            _ => BiosData.FanMode.Default
        };
        var gpu = Enum.Parse<BiosData.GpuPowerLevel>((ProgramGpu.SelectedItem as ComboBoxItem)?.Tag as string ?? "Maximum");
        return new FanProgramData(name, mode, gpu, levels);
    }

    private async Task<bool> SaveCurrent() {
        FanProgramData? data = Collect(out string? error);
        if(data == null) {
            SaveStatus.Text = error;
            return false;
        }
        string? old = editing;
        await hw.InvokeAsync(() => {
            if(old != null && old != data.Name) {
                Config.FanProgram.Remove(old);
                if(Config.FanProgramDefault == old) Config.FanProgramDefault = data.Name;
                if(Config.FanProgramDefaultAlt == old) Config.FanProgramDefaultAlt = data.Name;
            }
            Config.FanProgram[data.Name] = data;
            Config.Save();
            // Restart a running program so the new curve takes effect
            if(hw.Program.IsEnabled && (hw.Program.GetName() == old || hw.Program.GetName() == data.Name))
                hw.RunProgram(data.Name, hw.Program.IsAlternate);
        });
        editing = data.Name;
        RefreshList(data.Name);
        SaveStatus.Text = $"Saved at {DateTime.Now:HH:mm:ss}";
        return true;
    }

    private async void OnSave(object sender, RoutedEventArgs e) => await SaveCurrent();

    private async void OnSaveAndRun(object sender, RoutedEventArgs e) {
        if(await SaveCurrent() && editing != null) {
            string name = editing;
            await hw.InvokeAsync(() => hw.RunProgram(name));
            SaveStatus.Text = $"Saved and running {name}";
        }
    }

    private void OnRevert(object sender, RoutedEventArgs e) {
        if(editing != null && Config.FanProgram.TryGetValue(editing, out FanProgramData? data))
            Load(data);
    }

    private string UniqueName(string baseName) {
        string name = baseName;
        for(int i = 2; Config.FanProgram.ContainsKey(name); i++)
            name = $"{baseName} {i}";
        return name;
    }

    private async void OnAddProgram(object sender, RoutedEventArgs e) {
        string name = UniqueName("Custom");
        var data = new FanProgramData(name, BiosData.FanMode.Default, BiosData.GpuPowerLevel.Maximum,
            new SortedDictionary<byte, byte[]> {
                [0] = new byte[] { 0, 0 },
                [45] = new byte[] { 22, 22 },
                [60] = new byte[] { 30, 32 },
                [75] = new byte[] { 42, 46 },
                [85] = new byte[] { 55, 57 }
            });
        await hw.InvokeAsync(() => { Config.FanProgram[name] = data; Config.Save(); });
        RefreshList(name);
    }

    private async void OnDuplicateProgram(object sender, RoutedEventArgs e) {
        if(editing == null || !Config.FanProgram.TryGetValue(editing, out FanProgramData? source))
            return;
        string name = UniqueName(source.Name + " copy");
        var levels = new SortedDictionary<byte, byte[]>(source.Level.ToDictionary(p => p.Key, p => (byte[]) p.Value.Clone()));
        var data = new FanProgramData(name, source.FanMode, source.GpuPower, levels);
        await hw.InvokeAsync(() => { Config.FanProgram[name] = data; Config.Save(); });
        RefreshList(name);
    }

    private async void OnDeleteProgram(object sender, RoutedEventArgs e) {
        if(editing == null)
            return;
        string name = editing;
        var dialog = new ContentDialog {
            XamlRoot = XamlRoot,
            Title = $"Delete {name}?",
            Content = "The fan program is removed from OmenMon.xml.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if(await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        await hw.InvokeAsync(() => {
            if(hw.Program.IsEnabled && hw.Program.GetName() == name)
                hw.StopProgram();
            Config.FanProgram.Remove(name);
            if(Config.FanProgramDefault == name) Config.FanProgramDefault = "";
            if(Config.FanProgramDefaultAlt == name) Config.FanProgramDefaultAlt = "";
            Config.Save();
        });
        editing = null;
        RefreshList(Config.FanProgram.Keys.FirstOrDefault());
    }

}
