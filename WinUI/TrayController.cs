using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OmenMon.Hardware.Bios;
using OmenMon.Hardware.Platform;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI;

// Notification-area icon: live temperature, tooltip summary and a quick menu
public sealed class TrayController : IDisposable {

    private readonly HardwareService hw;
    private readonly TaskbarIcon icon;
    private readonly BitmapImage staticIcon;
    private readonly MenuFlyout menu = new();
    private readonly DynamicTrayIcon dynamicIcon = new();
    private string lastText = "";
    private bool? lastWarm;

    public TrayController(HardwareService hw) {
        this.hw = hw;

        staticIcon = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "IconTray.ico")));

        CreateMenu();
        menu.Opening += (_, _) => RefreshMenu();

        icon = new TaskbarIcon {
            ToolTipText = "OmenMon",
            ContextMenuMode = ContextMenuMode.SecondWindow,
            ContextFlyout = menu,
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(() => App.Current.ToggleWindow())
        };
        if(Config.GuiDynamicIcon)
            SetDynamicIcon("--", false);
        else
            icon.IconSource = staticIcon;
        icon.ForceCreate(false);

        hw.Updated += snapshot => App.Current.Dispatcher.TryEnqueueSafe(() => Update(snapshot));
        hw.Profiles.Changed += () => App.Current.Dispatcher.TryEnqueueSafe(RefreshMenu);
        hw.Notice += text => App.Current.Dispatcher.TryEnqueueSafe(() => Notify("OmenMon", text));
        hw.ProgramStatus += (severity, message) => {
            if(severity == FanProgram.Severity.Important)
                App.Current.Dispatcher.TryEnqueueSafe(() => Notify("Fan program", message));
        };
    }

    // Switches between the live temperature icon and the static logo
    public void ApplyIconSetting() {
        lastText = "";
        lastWarm = null;
        if(Config.GuiDynamicIcon)
            SetDynamicIcon(hw.Last?.MaxTemperature.ToString() ?? "--", false);
        else {
            icon.IconSource = staticIcon;
            dynamicIcon.Release();
        }
        if(hw.Last != null)
            Update(hw.Last);
    }

    // H.NotifyIcon's GeneratedIconSource leaks one HICON per change
    // (Icon.FromHandle(GetHicon()) with no DestroyIcon), which runs the
    // process out of GDI handles in a few hours. The icon is drawn here
    // instead and the previous handle is freed once the shell has the new one.
    private void SetDynamicIcon(string text, bool warm) {
        if(icon.IconSource != null)
            icon.IconSource = null;
        icon.Icon = dynamicIcon.Render(text, warm, Config.GuiDynamicIconHasBackground);
        dynamicIcon.ReleasePrevious();
    }

    private void Update(HardwareSnapshot s) {
        RefreshState();
        if(Config.GuiDynamicIcon) {
            string text = s.MaxTemperature.ToString();
            bool warm = s.FanMode == BiosData.FanMode.Performance || s.FanMax;
            if(text != lastText || warm != lastWarm) {
                SetDynamicIcon(text, warm);
                lastText = text;
                lastWarm = warm;
            }
        }

        string fans = string.Join(" / ", s.Fans.Select(f => f.Speed.ToString()));
        string state = s.Control switch {
            FanControlState.Program => "Program: " + s.ProgramName,
            FanControlState.Max => "Max fans",
            FanControlState.Off => "Fans off",
            FanControlState.Constant => "Constant speed",
            _ => s.FanMode.ToString()
        };
        string tip = $"OmenMon · {s.MaxTemperature}°C\nFans {fans} rpm\n{state}";
        if(s.GameName != null)
            tip += $"\nGame: {s.GameName}";
        icon.ToolTipText = tip.Length > 127 ? tip[..127] : tip;
    }

    public void Notify(string title, string message) {
        if(Config.GuiTipDuration <= 0)
            return;
        try {
            icon.ShowNotification(title, message);
        } catch { }
    }

    // The menu items are created once and updated in place. H.NotifyIcon hands
    // the items to its own flyout in a second window when ContextFlyout is set,
    // so a menu that is only filled in its Opening event stays empty there.
    private MenuFlyoutItem showItem = null!;
    private readonly List<(RadioMenuFlyoutItem Item, BiosData.FanMode Mode)> modeItems = new();
    private ToggleMenuFlyoutItem maxItem = null!;
    private MenuFlyoutSubItem programsItem = null!;
    private MenuFlyoutSubItem profilesItem = null!;
    private ToggleMenuFlyoutItem gamesItem = null!;
    private ToggleMenuFlyoutItem scheduleItem = null!;
    private ToggleMenuFlyoutItem backlightItem = null!;

    private void CreateMenu() {
        showItem = new MenuFlyoutItem { Text = "Show OmenMon" };
        showItem.Click += (_, _) => App.Current.ToggleWindow();
        menu.Items.Add(showItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        foreach(var (label, mode) in new[] {
            ("Default", BiosData.FanMode.Default),
            ("Performance", BiosData.FanMode.Performance),
            ("Cool", BiosData.FanMode.Cool) }) {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "mode" };
            item.Click += (_, _) => hw.Post(() => hw.SetAuto(mode));
            menu.Items.Add(item);
            modeItems.Add((item, mode));
        }

        maxItem = new ToggleMenuFlyoutItem { Text = "Max fans" };
        maxItem.Click += (_, _) => { bool flag = maxItem.IsChecked; hw.Post(() => hw.SetMax(flag)); };
        menu.Items.Add(maxItem);

        programsItem = new MenuFlyoutSubItem { Text = "Fan program" };
        menu.Items.Add(programsItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        profilesItem = new MenuFlyoutSubItem { Text = "Profile" };
        menu.Items.Add(profilesItem);

        gamesItem = new ToggleMenuFlyoutItem { Text = "Game detection" };
        gamesItem.Click += (_, _) => {
            hw.Games.Settings.Enabled = gamesItem.IsChecked;
            hw.Games.Save();
            hw.Games.CheckNow();
        };
        menu.Items.Add(gamesItem);

        scheduleItem = new ToggleMenuFlyoutItem { Text = "Schedule" };
        scheduleItem.Click += (_, _) => {
            hw.Profiles.Settings.ScheduleEnabled = scheduleItem.IsChecked;
            hw.Profiles.Save();
            hw.Profiles.EvaluateNow();
        };
        menu.Items.Add(scheduleItem);

        backlightItem = new ToggleMenuFlyoutItem { Text = "Keyboard backlight" };
        backlightItem.Click += (_, _) => { bool on = backlightItem.IsChecked; hw.Post(() => hw.SetKbdBacklight(on)); };
        menu.Items.Add(backlightItem);

        menu.Items.Add(new MenuFlyoutSeparator());
        var exit = new MenuFlyoutItem { Text = "Exit" };
        exit.Click += (_, _) => App.Current.Exit();
        menu.Items.Add(exit);

        RefreshMenu();
    }

    private void RefreshMenu() {
        RefreshLists();
        RefreshState();
    }

    // Check marks and labels; cheap, runs with every hardware update
    private void RefreshState() {
        HardwareSnapshot? s = hw.Last;
        showItem.Text = App.Current.Window?.IsShown == true ? "Hide OmenMon" : "Show OmenMon";
        foreach(var (item, mode) in modeItems)
            item.IsChecked = s != null && s.Control == FanControlState.Auto && s.FanMode == mode;
        maxItem.IsChecked = s?.FanMax == true;
        profilesItem.Text = hw.Profiles.Active is { } active ? $"Profile: {active.Name}" : "Profile";
        gamesItem.Text = s?.GameName is { } game ? $"Game detection ({game})" : "Game detection";
        gamesItem.IsChecked = hw.Games.Settings.Enabled;
        scheduleItem.IsChecked = hw.Profiles.Settings.ScheduleEnabled;
        backlightItem.IsEnabled = hw.KbdBacklightSupported;
        backlightItem.IsChecked = hw.KbdBacklightOn;
        foreach(var item in programsItem.Items.OfType<RadioMenuFlyoutItem>())
            item.IsChecked = s?.ProgramName == item.Text;
        foreach(var item in profilesItem.Items.OfType<RadioMenuFlyoutItem>())
            item.IsChecked = hw.Profiles.Active?.Id == item.Tag as string;
    }

    // Program and profile submenus; rebuilt only when profiles change or the menu opens
    private void RefreshLists() {
        HardwareSnapshot? s = hw.Last;
        programsItem.Items.Clear();
        foreach(string name in Config.FanProgram.Keys) {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = "program", IsChecked = s?.ProgramName == name };
            string programName = name;
            item.Click += (_, _) => hw.Post(() => hw.RunProgram(programName));
            programsItem.Items.Add(item);
        }
        programsItem.Items.Add(new MenuFlyoutSeparator());
        var stop = new MenuFlyoutItem { Text = "Stop program", IsEnabled = s?.ProgramName != null };
        stop.Click += (_, _) => hw.Post(hw.StopProgram);
        programsItem.Items.Add(stop);

        profilesItem.Items.Clear();
        foreach(PowerProfile profile in hw.Profiles.Settings.Profiles) {
            var item = new RadioMenuFlyoutItem {
                Text = profile.Name,
                GroupName = "profile",
                IsChecked = hw.Profiles.Active?.Id == profile.Id,
                Tag = profile.Id,
                Icon = new FontIcon { Glyph = profile.Glyph }
            };
            string id = profile.Id;
            item.Click += (_, _) => hw.Profiles.Choose(id);
            profilesItem.Items.Add(item);
        }
        profilesItem.Items.Add(new MenuFlyoutSeparator());
        var automatic = new MenuFlyoutItem { Text = "Back to automatic", IsEnabled = hw.Profiles.IsManual };
        automatic.Click += (_, _) => hw.Profiles.Choose(null);
        profilesItem.Items.Add(automatic);
    }

    public void Dispose() {
        try {
            icon.Dispose();
        } catch { }
        dynamicIcon.Release();
    }

}

// Draws the temperature icon and owns its HICON, so each one is destroyed
internal sealed class DynamicTrayIcon {

    private const int Size = 32;
    private static readonly System.Drawing.Color CoolColor = System.Drawing.Color.FromArgb(255, 0x1F, 0x6F, 0xB2);
    private static readonly System.Drawing.Color WarmColor = System.Drawing.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);

    private System.Drawing.Icon? current;
    private System.Drawing.Icon? previous;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    public System.Drawing.Icon Render(string text, bool warm, bool background) {
        using var bitmap = new System.Drawing.Bitmap(Size, Size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using(var g = System.Drawing.Graphics.FromImage(bitmap)) {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(System.Drawing.Color.Transparent);

            if(background) {
                using var path = RoundedRect(new System.Drawing.RectangleF(0, 0, Size, Size), 6);
                using var fill = new System.Drawing.SolidBrush(warm ? WarmColor : CoolColor);
                g.FillPath(fill, path);
            }

            // Shrink the font until the text fits, three digits included
            float fontSize = 20;
            System.Drawing.Font font = new("Segoe UI", fontSize, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            while(fontSize > 8 && g.MeasureString(text, font).Width > Size + 4) {
                font.Dispose();
                fontSize -= 1;
                font = new("Segoe UI", fontSize, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            }
            using(font) {
                using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
                using var format = new System.Drawing.StringFormat {
                    Alignment = System.Drawing.StringAlignment.Center,
                    LineAlignment = System.Drawing.StringAlignment.Center
                };
                g.DrawString(text, font, brush, new System.Drawing.RectangleF(-4, 0, Size + 8, Size + 2), format);
            }
        }

        // The previous icon stays alive until the caller has handed the new one to the shell
        if(previous != null)
            Destroy(previous);
        previous = current;
        current = System.Drawing.Icon.FromHandle(bitmap.GetHicon());
        return current;
    }

    public void ReleasePrevious() {
        if(previous != null) {
            Destroy(previous);
            previous = null;
        }
    }

    public void Release() {
        ReleasePrevious();
        if(current != null) {
            Destroy(current);
            current = null;
        }
    }

    private static void Destroy(System.Drawing.Icon icon) {
        IntPtr handle = icon.Handle;
        icon.Dispose();
        DestroyIcon(handle);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(System.Drawing.RectangleF r, float radius) {
        float d = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

}
