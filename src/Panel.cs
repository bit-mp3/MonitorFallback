using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

internal sealed class Panel
{
    internal const int PanelWidth = 474;
    internal readonly FrameworkElement Root;
    internal readonly RadioButton Custom;
    internal readonly ComboBox Languages;
    private Language language;
    private string hintKey = "Default";
    private string hintValue;
    private readonly Action<Language> persistLanguage;
    internal readonly TextBox PixelsWide, PixelsHigh;
    internal readonly Button Apply, Startup;
    internal readonly RadioButton[] Options = new RadioButton[Resolution.Presets.Length];
    private readonly TextBlock hint, state, mode, detail, title;
    private readonly DispatcherTimer timer = new DispatcherTimer();
    private readonly Action<Resolution> save;
    private Resolution selected;
    private bool installed, pending, running;
    private readonly string folder = AppDomain.CurrentDomain.BaseDirectory;

    internal Panel(Resolution preferred, Action<Resolution> persist, Language initialLanguage,
        Action<Language> saveLanguage)
    {
        save = persist;
        persistLanguage = saveLanguage;
        language = initialLanguage;
        selected = preferred;
        using (var stream = typeof(Panel).Assembly.GetManifestResourceStream("Panel.xaml"))
            Root = (FrameworkElement)XamlReader.Load(stream);
        Apply = Get<Button>("Apply");
        Startup = Get<Button>("Startup");
        hint = Get<TextBlock>("Hint");
        state = Get<TextBlock>("State");
        title = Get<TextBlock>("ActiveTitle");
        mode = Get<TextBlock>("Mode");
        detail = Get<TextBlock>("Detail");

        Languages = Get<ComboBox>("Languages");
        Languages.ItemsSource = Language.All;
        Languages.SelectedItem = language;
        Custom = Get<RadioButton>("Custom");
        PixelsWide = Get<TextBox>("PixelsWide");
        PixelsHigh = Get<TextBox>("PixelsHigh");
        PixelsWide.Text = preferred.Width.ToString();
        PixelsHigh.Text = preferred.Height.ToString();
        Custom.IsChecked = preferred.IsCustom;
        Custom.Checked += delegate { ReadCustom(); };
        PixelsWide.TextChanged += delegate { ReadCustom(); };
        PixelsHigh.TextChanged += delegate { ReadCustom(); };
        PixelsWide.GotKeyboardFocus += delegate { PixelsWide.SelectAll(); };
        PixelsHigh.GotKeyboardFocus += delegate { PixelsHigh.SelectAll(); };

        foreach (Resolution preset in Resolution.Presets)
        {
            var label = new Grid();
            label.Children.Add(new TextBlock { Text = preset.Dimensions, FontSize = 15 });
            label.Children.Add(new TextBlock { Text = preset.Label, FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            var option = new RadioButton { GroupName = "DisplayMode", Content = label, IsChecked = preset == selected };
            option.Checked += delegate
            {
                selected = preset;
                Apply.IsEnabled = true;
                ShowHint("Selected", preset.Dimensions);
            };
            Options[Array.IndexOf(Resolution.Presets, preset)] = option;
            Get<StackPanel>("Options").Children.Add(option);
        }
        Apply.Click += delegate { SaveSelected(); };
        Startup.Click += delegate { UpdateStartup(); };
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += delegate { Refresh(); };
        Languages.SelectionChanged += delegate
        {
            var next = Languages.SelectedItem as Language;
            if (next == null || next == language) return;
            language = next;
            Translate();
            try { persistLanguage(language); }
            catch (Exception) { ShowHint("LanguageError"); }
        };
        Translate();
    }

    private void ShowHint(string key, string value = null)
    {
        hintKey = key;
        hintValue = value;
        hint.Text = string.Format(language[key], value);
    }

    private void Translate()
    {
        Root.Language = System.Windows.Markup.XmlLanguage.GetLanguage(language.Code);
        Languages.ToolTip = language["Language"];
        AutomationProperties.SetName(Languages, language["Language"]);
        Get<TextBlock>("Heading").Text = language["Heading"];
        Get<TextBlock>("Rate").Text = "60 " + language["Hz"];
        Custom.Content = language["Custom"];
        AutomationProperties.SetName(Custom, language["Custom"]);
        PixelsWide.ToolTip = language["Width"];
        PixelsHigh.ToolTip = language["Height"];
        AutomationProperties.SetName(PixelsWide, language["Width"]);
        AutomationProperties.SetName(PixelsHigh, language["Height"]);
        Apply.Content = language["Save"];
        for (int i = 0; i < Options.Length; i++)
        {
            var preset = Resolution.Presets[i];
            AutomationProperties.SetName(Options[i], preset.Label + ", " + preset.Dimensions + ", 60 " + language["Hz"]);
        }
        ShowHint(hintKey, hintValue);
        Refresh();
    }

    private T Get<T>(string name) where T : class { return (T)Root.FindName(name); }

    private void ReadCustom()
    {
        if (Custom.IsChecked != true)
        {
            Custom.IsChecked = true;
            return;
        }
        selected = Resolution.FromInput(PixelsWide.Text, PixelsHigh.Text);
        Apply.IsEnabled = selected != null;
        if (selected == null)
        {
            ShowHint("Invalid");
            return;
        }
        ShowHint("CustomHint");
    }

    private bool WorkerInstalled()
    {
        string worker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "MonitorFallback", "MonitorFallback.Background.exe");
        if (!File.Exists(worker)) return false;
        var version = FileVersionInfo.GetVersionInfo(worker);
        return version.FileMajorPart > 2 || (version.FileMajorPart == 2 && version.FileMinorPart >= 1);
    }

    internal void Refresh()
    {
        try
        {
            installed = WorkerInstalled();
            var processes = Process.GetProcessesByName("MonitorFallback.Background");
            running = false;
            using (var self = Process.GetCurrentProcess())
                foreach (var process in processes)
                    using (process)
                        if (process.SessionId == self.SessionId) running = true;
            state.Text = language[running ? "Running" : "Stopped"];
            Startup.Content = language[installed && running ? "Disable" : running ? "Update" : "Enable"];
            string current = DisplayDevices.CurrentVirtualMode();
            title.Text = language[current != null ? "Virtual" : "Physical"];
            bool active = current != null;
            string display = current ?? DisplayDevices.CurrentPrimaryMode();
            string[] parts = (display ?? language["NoSignal"]).Split('·');
            mode.Text = parts[0].Trim();
            detail.Text = parts.Length > 1 ? parts[1].Trim() + " " + language["Hz"] : "";
            for (int i = 0; i < Options.Length; i++)
            {
                var preset = Resolution.Presets[i];
                Options[i].IsEnabled = !active || DisplayDevices.TryMode(preset, false);
            }
            Apply.IsEnabled = selected != null && (selected.IsCustom ||
                Options[Array.IndexOf(Resolution.Presets, selected)].IsEnabled);
        }
        catch (Exception) { ShowHint("ReadError"); }
    }

    private void SaveSelected()
    {
        try
        {
            if (selected == null) return;
            bool active = DisplayDevices.CurrentVirtualMode() != null;
            bool available = active && DisplayDevices.TryMode(selected, false);
            if (!selected.IsCustom && !available && active)
            {
                ShowHint("Rejected");
                return;
            }
            save(selected);
            string key = "SavedLater";
            if (!installed || !running) key = "SavedStartup";
            else if (available) key = "SavedActive";
            else if (selected.IsCustom && !DriverModes.CanConfigure()) key = "SavedDriver";
            ShowHint(key, selected.Dimensions);
        }
        catch (Exception) { ShowHint("SaveError"); }
    }

    private void UpdateStartup()
    {
        if (pending) return;
        try
        {
            bool remove = installed && running;
            string script = Path.Combine(folder, "Autostart.ps1");
            if (!File.Exists(script)) { ShowHint("Extract"); return; }
            var info = new ProcessStartInfo {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"" + (remove ? " -Remove" : ""),
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = folder
            };
            pending = true;
            Startup.IsEnabled = false;
            ShowHint("Updating");
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.Exited += delegate
            {
                Root.Dispatcher.BeginInvoke(new Action(delegate
                {
                    pending = false;
                    Startup.IsEnabled = true;
                    ShowHint(process.ExitCode == 0 ? (remove ? "Disabled" : "Enabled") : "StartupError");
                    process.Dispose();
                    Refresh();
                }));
            };
            process.Start();
        }
        catch (Exception)
        {
            pending = false;
            Startup.IsEnabled = true;
            ShowHint("StartupError");
        }
    }

    // Hide the native caption icon while keeping the standard system menu and buttons.
    private const int ExtendedStyle = -20;
    private const int DialogModalFrame = 1;
    private const int SetIcon = 0x80;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int style);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr kind, IntPtr image);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    internal static void StyleCaption(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        SetWindowLong(hwnd, ExtendedStyle, GetWindowLong(hwnd, ExtendedStyle) | DialogModalFrame);
        SendMessage(hwnd, SetIcon, IntPtr.Zero, IntPtr.Zero);
        SendMessage(hwnd, SetIcon, new IntPtr(1), IntPtr.Zero);
        const uint frameChanged = 0x20, noMove = 2, noSize = 1, noZOrder = 4, noActivate = 0x10;
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, frameChanged | noMove | noSize | noZOrder | noActivate);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            if (args.Length != 1 || (args[0] != "--check" && args[0] != "--test" && args[0] != "--run"))
                return 2;
            return Program.Run(args);
        }
        var app = new Application();
        var panel = new Panel(Resolution.Load(), r => r.Save(), Language.Load(), item => item.Save());
        var workArea = SystemParameters.WorkArea;
        panel.Root.Width = PanelWidth;
        var viewport = new Viewbox { Child = panel.Root, StretchDirection = StretchDirection.DownOnly };
        var window = new Window {
            Title = "MonitorFallback", SizeToContent = SizeToContent.WidthAndHeight,
            MaxWidth = workArea.Width, MaxHeight = workArea.Height,
            ResizeMode = ResizeMode.CanMinimize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = viewport, Background = new SolidColorBrush(Color.FromRgb(27, 27, 29))
        };
        window.SourceInitialized += delegate { StyleCaption(window); };
        panel.timer.Start();
        return app.Run(window);
    }
}
