using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

internal sealed class Panel
{
    internal readonly FrameworkElement Root;
    internal readonly Button Apply, Startup;
    internal readonly RadioButton[] Options = new RadioButton[Resolution.Presets.Length];
    private readonly TextBlock hint, state, mode, detail, title;
    private readonly DispatcherTimer timer = new DispatcherTimer();
    private readonly Action<Resolution> save;
    private Resolution selected;
    private bool installed, pending, running;
    private readonly string folder = AppDomain.CurrentDomain.BaseDirectory;

    internal Panel(Resolution preferred, Action<Resolution> persist)
    {
        save = persist;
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

        foreach (Resolution preset in Resolution.Presets)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = preset.Label, FontSize = 14, FontWeight = FontWeights.SemiBold });
            label.Children.Add(new TextBlock { Text = preset.Dimensions, FontSize = 15, Margin = new Thickness(0, 7, 0, 0) });
            var option = new RadioButton { GroupName = "DisplayMode", Content = label,
                Margin = new Thickness(5, 0, 5, 0), IsChecked = preset == selected };
            AutomationProperties.SetName(option, preset.Label + ", " + preset.Dimensions + ", 60 Гц");
            option.Checked += delegate
            {
                selected = preset;
                hint.Text = "Выбрано " + preset.Dimensions + ". Нажмите «Сохранить», чтобы применить настройку.";
            };
            Options[Array.IndexOf(Resolution.Presets, preset)] = option;
            Get<UniformGrid>("Options").Children.Add(option);
        }
        Apply.Click += delegate { SaveSelected(); };
        Startup.Click += delegate { UpdateStartup(); };
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += delegate { Refresh(); };
        hint.Text = "Настройка действует только на виртуальный монитор. Частота основного экрана сохраняется.";
        Refresh();
    }

    private T Get<T>(string name) where T : class { return (T)Root.FindName(name); }

    private bool WorkerInstalled()
    {
        string worker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "MonitorFallback", "MonitorFallback.Background.exe");
        return File.Exists(worker) && FileVersionInfo.GetVersionInfo(worker).FileMajorPart == 2;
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
            state.Text = running ? "Автопереключение работает" : "Автопереключение выключено";
            Get<System.Windows.Shapes.Ellipse>("StateDot").Fill = running ? Brushes.Aquamarine : Brushes.LightSlateGray;
            if (!pending) Startup.Content = installed && running ? "Отключить автозапуск" :
                running ? "Обновить автозапуск" : "Включить автозапуск";
            string current = DisplayDevices.CurrentVirtualMode();
            bool active = current != null;
            title.Text = active ? "Виртуальный экран" : "Основной экран";
            string[] parts = active ? current.Split('·') : DisplayDevices.CurrentPrimaryMode().Split('·');
            mode.Text = parts[0].Trim();
            detail.Text = (parts.Length > 1 ? parts[1].Trim() + "   /   " : "") +
                (active ? "Резервный режим" : "Физический монитор");
            for (int i = 0; i < Options.Length; i++)
            {
                var preset = Resolution.Presets[i];
                Options[i].IsEnabled = !active || DisplayDevices.TryMode(preset, false);
            }
            Apply.IsEnabled = Options[Array.IndexOf(Resolution.Presets, selected)].IsEnabled;
        }
        catch (Exception error) { hint.Text = error.Message; }
    }

    private void SaveSelected()
    {
        try
        {
            if (DisplayDevices.CurrentVirtualMode() != null && !DisplayDevices.TryMode(selected, false))
            {
                hint.Text = "Драйвер отклонил этот режим. Выберите другое разрешение.";
                return;
            }
            save(selected);
            hint.Text = "Сохранено " + selected.Dimensions + ". " + (installed && running
                ? "Режим применяется при работе резервного экрана."
                : "Включите или обновите автозапуск для применения.");
        }
        catch (Exception error) { hint.Text = "Не удалось сохранить настройку. " + error.Message; }
    }

    private void UpdateStartup()
    {
        if (pending) return;
        try
        {
            bool remove = installed && running;
            string script = Path.Combine(folder, "Autostart.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException("Распакуйте архив целиком.");
            var info = new ProcessStartInfo {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"" + (remove ? " -Remove" : ""),
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = folder
            };
            pending = true;
            Startup.IsEnabled = false;
            hint.Text = "Windows обновляет автозапуск…";
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.Exited += delegate
            {
                Root.Dispatcher.BeginInvoke(new Action(delegate
                {
                    pending = false;
                    Startup.IsEnabled = true;
                    hint.Text = process.ExitCode == 0 ? (remove ? "Автозапуск отключён." : "Автозапуск включён.")
                        : "Не удалось обновить автозапуск. Проверьте комплектность архива и права администратора.";
                    process.Dispose();
                    Refresh();
                }));
            };
            process.Start();
        }
        catch (Exception error)
        {
            pending = false;
            Startup.IsEnabled = true;
            hint.Text = error.Message;
        }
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
        var panel = new Panel(Resolution.Load(), r => r.Save());
        var workArea = SystemParameters.WorkArea;
        panel.Root.Width = 680;
        var viewport = new Viewbox { Child = panel.Root, StretchDirection = StretchDirection.DownOnly };
        var window = new Window {
            Title = "MonitorFallback", SizeToContent = SizeToContent.WidthAndHeight,
            MaxWidth = workArea.Width, MaxHeight = workArea.Height,
            ResizeMode = ResizeMode.CanMinimize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = viewport, Background = new SolidColorBrush(Color.FromRgb(16, 20, 30))
        };
        panel.timer.Start();
        return app.Run(window);
    }
}
