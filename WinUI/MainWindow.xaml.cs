using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmenMon.Library;
using OmenMon.WinUI.Pages;
using OmenMon.WinUI.Services;
using WinRT.Interop;

namespace OmenMon.WinUI;

public sealed partial class MainWindow : Window {

    private readonly IntPtr hwnd;

    public bool IsShown => AppWindow.IsVisible;

    public MainWindow() {
        InitializeComponent();

        hwnd = WindowNative.GetWindowHandle(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Icon.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 820));
        if(AppWindow.Presenter is OverlappedPresenter presenter) {
            presenter.IsAlwaysOnTop = Config.GuiStayOnTop;
            presenter.PreferredMinimumWidth = 760;
            presenter.PreferredMinimumHeight = 560;
        }
        CenterOnScreen();

        // Closing hides to the tray unless configured to exit
        AppWindow.Closing += (_, e) => {
            if(App.Current.IsExiting)
                return;
            if(Config.GuiCloseWindowExit) {
                e.Cancel = true;
                App.Current.Exit();
                return;
            }
            e.Cancel = true;
            HideToTray();
        };

        Activated += (_, e) => {
            if(e.WindowActivationState != WindowActivationState.Deactivated)
                App.Current.Hardware.MonitorActive = true;
        };

        App.Current.Hardware.Updated += snapshot => DispatcherQueue.TryEnqueueSafe(() => {
            TitleStatus.Text = $"{snapshot.MaxTemperature}°C"
                + (snapshot.ProfileName != null ? $"  ·  {snapshot.ProfileName}" : "")
                + (snapshot.FullPower ? "" : "  ·  on battery");
        });

        Nav.SelectedItem = Nav.MenuItems[0];
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) {
        Type page = args.IsSettingsSelected ? typeof(SettingsPage) :
            (args.SelectedItemContainer?.Tag as string) switch {
                "Programs" => typeof(ProgramsPage),
                "Games" => typeof(GamesPage),
                "Profiles" => typeof(ProfilesPage),
                "Keyboard" => typeof(KeyboardPage),
                "Graphics" => typeof(GraphicsPage),
                "About" => typeof(AboutPage),
                _ => typeof(DashboardPage)
            };
        if(ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page);
    }

    public void BringToFront() {
        AppWindow.Show();
        App.Current.Hardware.MonitorActive = true;
        App.Current.Hardware.Post(() => App.Current.Hardware.Publish(true));
        if(AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        // Briefly topmost so it comes up even when started from a background task
        if(AppWindow.Presenter is OverlappedPresenter p) {
            p.IsAlwaysOnTop = true;
            p.IsAlwaysOnTop = Config.GuiStayOnTop;
        }
        SetForegroundWindow(hwnd);
        Activate();
    }

    public void HideToTray() {
        AppWindow.Hide();
        App.Current.Hardware.MonitorActive = false;
    }

    public void SetStayOnTop(bool flag) {
        if(AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = flag;
    }

    public void ShowError(string message) {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void CenterOnScreen() {
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(
            work.X + Math.Max(0, (work.Width - size.Width) / 2),
            work.Y + Math.Max(0, (work.Height - size.Height) / 2)));
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

}
