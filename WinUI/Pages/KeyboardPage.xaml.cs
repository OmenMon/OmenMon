using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OmenMon.Hardware.Bios;
using OmenMon.Library;
using OmenMon.WinUI.Services;
using Windows.UI;

namespace OmenMon.WinUI.Pages;

public sealed partial class KeyboardPage : Page {

    private readonly HardwareService hw = App.Current.Hardware;
    private readonly Color[] colors = new Color[4];
    private bool loading = true;

    public KeyboardPage() {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync() {
        var (backlightSupported, colorSupported, on, table) = await hw.InvokeAsync(() => {
            bool b = hw.Platform.System.GetKbdBacklightSupport();
            bool c = hw.Platform.System.GetKbdColorSupport();
            return (b, c, b && hw.Platform.System.GetKbdBacklight() == BiosData.Backlight.On,
                c ? hw.Platform.System.GetKbdColor() : new BiosData.ColorTable());
        });

        loading = true;
        BacklightSwitch.IsEnabled = backlightSupported;
        BacklightSwitch.IsOn = on;
        UnsupportedBar.IsOpen = !colorSupported;
        KeyboardArt.IsHitTestVisible = colorSupported;
        for(int i = 0; i < 4 && i < table.Zone.Length; i++)
            colors[i] = Color.FromArgb(255, table.Zone[i].Red, table.Zone[i].Green, table.Zone[i].Blue);
        loading = false;

        Paint();
        BuildPresets();
    }

    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";
    private string Param => string.Join(":", colors.Select(Hex));

    private void Paint() {
        Button[] zones = { ZoneRight, ZoneMiddle, ZoneLeft, ZoneWasd };
        double dim = BacklightSwitch.IsOn ? 1 : 0.35;
        for(int i = 0; i < 4; i++) {
            Color c = colors[i];
            zones[i].Background = new SolidColorBrush(Color.FromArgb(255, (byte) (c.R * dim), (byte) (c.G * dim), (byte) (c.B * dim)));
            zones[i].Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(c);
            zones[i].Resources["ButtonBackgroundPressed"] = new SolidColorBrush(c);
        }
        HexBox.Text = Param;
    }

    private async Task WriteColors() {
        string param = Param;
        var table = new BiosData.ColorTable(param);
        await hw.InvokeAsync(() => hw.SetKbdColor(table, param));
        KbdStatus.Text = "Applied";
    }

    private async void OnBacklightToggled(object sender, RoutedEventArgs e) {
        if(loading)
            return;
        bool on = BacklightSwitch.IsOn;
        await hw.InvokeAsync(() => hw.SetKbdBacklight(on));
        Paint();
    }

    private void OnZoneClick(object sender, RoutedEventArgs e) {
        int zone = int.Parse((string) ((FrameworkElement) sender).Tag);
        var picker = new ColorPicker {
            Color = colors[zone],
            IsAlphaEnabled = false,
            IsMoreButtonVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Ring
        };
        var flyout = new Flyout { Content = picker };
        picker.ColorChanged += (_, args) => {
            colors[zone] = args.NewColor;
            Paint();
        };
        flyout.Closed += async (_, _) => await WriteColors();
        flyout.ShowAt((FrameworkElement) sender);
    }

    private async void OnApplyHex(object sender, RoutedEventArgs e) {
        try {
            var table = new BiosData.ColorTable(HexBox.Text.Trim());
            for(int i = 0; i < 4 && i < table.Zone.Length; i++)
                colors[i] = Color.FromArgb(255, table.Zone[i].Red, table.Zone[i].Green, table.Zone[i].Blue);
            Paint();
            await WriteColors();
        } catch {
            KbdStatus.Text = "Use four hex colours, e.g. FF0000:00FF00:0000FF:FFFFFF";
        }
    }

    private void BuildPresets() {
        PresetGrid.Children.Clear();
        foreach(var (name, table) in Config.ColorPreset) {
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            for(int i = 0; i < table.Zone.Length; i++)
                swatches.Children.Add(new Border {
                    Width = 36, Height = 22, CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(255, table.Zone[i].Red, table.Zone[i].Green, table.Zone[i].Blue))
                });

            var apply = new Button {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(14, 10, 14, 10),
                Content = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, swatches } }
            };
            BiosData.ColorTable preset = table;
            string presetName = name;
            apply.Click += async (_, _) => {
                for(int i = 0; i < 4 && i < preset.Zone.Length; i++)
                    colors[i] = Color.FromArgb(255, preset.Zone[i].Red, preset.Zone[i].Green, preset.Zone[i].Blue);
                Paint();
                await WriteColors();
                KbdStatus.Text = $"Applied {presetName}";
            };

            var delete = new MenuFlyoutItem { Text = "Delete preset" };
            delete.Click += async (_, _) => {
                await hw.InvokeAsync(() => { Config.ColorPreset.Remove(presetName); Config.Save(); });
                BuildPresets();
            };
            apply.ContextFlyout = new MenuFlyout { Items = { delete } };
            PresetGrid.Children.Add(apply);
        }
    }

    private async void OnSavePreset(object sender, RoutedEventArgs e) {
        string name = PresetName.Text.Trim();
        if(name.Length == 0) {
            KbdStatus.Text = "Name the preset first";
            return;
        }
        var table = new BiosData.ColorTable(Param);
        await hw.InvokeAsync(() => { Config.ColorPreset[name] = table; Config.Save(); });
        PresetName.Text = "";
        KbdStatus.Text = $"Saved {name} (right-click a preset to delete it)";
        BuildPresets();
    }

}
