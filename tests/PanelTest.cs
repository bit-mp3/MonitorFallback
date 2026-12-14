using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class PanelTest
{
    [STAThread]
    static void Main(string[] args)
    {
        new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        CheckCaption();
        Resolution saved = null;
        Language savedLanguage = null;
        var russian = Language.Resolve("ru", System.Globalization.CultureInfo.InvariantCulture);
        var panel = new Panel(Resolution.Presets[2], value => saved = value, russian, value => savedLanguage = value);
        var root = panel.Root;
        double width = Panel.PanelWidth;
        root.Measure(new Size(width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
        root.UpdateLayout();
        SavePreview(root, args[0]);
        panel.PixelsWide.Text = "3440";
        panel.PixelsHigh.Text = "1440";
        root.UpdateLayout();
        SavePreview(root, Path.Combine(Path.GetDirectoryName(args[0]), "custom.png"));
        foreach (var tag in new[] { "de-DE", "en-GB", "es-MX", "fr-CA", "it-IT", "pl-PL",
            "pt-BR", "pt-PT", "ru-RU", "tr-TR", "uk-UA" })
        {
            var culture = new System.Globalization.CultureInfo(tag);
            if (Language.Resolve(null, culture).Code != culture.TwoLetterISOLanguageName)
                throw new Exception("Windows language detection failed: " + tag);
        }
        foreach (Language item in Language.All)
        {
            item.Validate();
            panel.Languages.SelectedItem = item;
            root.UpdateLayout();
            if (savedLanguage != item || (string)panel.Apply.Content != item["Save"] ||
                panel.PixelsWide.Text != "3440" || panel.PixelsHigh.Text != "1440" ||
                AutomationProperties.GetName(panel.PixelsHigh) != item["Height"] ||
                !panel.Apply.IsEnabled || panel.Custom.IsChecked != true || saved != null)
                throw new Exception("Language switch failed: " + item.Code);
            SavePreview(root, Path.Combine(Path.GetDirectoryName(args[0]), item.Code + ".png"));
            panel.PixelsWide.Text = "0";
            if (panel.Apply.IsEnabled || ((System.Windows.Controls.TextBlock)root.FindName("Hint")).Text != item["Invalid"])
                throw new Exception("Validation translation failed: " + item.Code);
            panel.PixelsWide.Text = "3440";
            Console.WriteLine("OK language " + item.Code);
        }
        if (Language.Resolve("invalid", new System.Globalization.CultureInfo("ja-JP")).Code != "en" ||
            Language.Resolve("uk", new System.Globalization.CultureInfo("en-US")).Code != "uk")
            throw new Exception("Language fallback failed");
        panel.Languages.SelectedItem = russian;
        if (!panel.Apply.IsEnabled || panel.Custom.IsChecked != true) throw new Exception("Custom input failed");
        var save = new ButtonAutomationPeer(panel.Apply);
        ((IInvokeProvider)save.GetPattern(PatternInterface.Invoke)).Invoke();
        root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
        if (saved == null || saved.Key != "3440x1440" || Resolution.Parse(saved.Key).Key != saved.Key)
            throw new Exception("Custom resolution failed");
        var xml = new System.Xml.XmlDocument();
        xml.LoadXml(DriverModes.Generate(saved));
        if (xml.SelectNodes("/vdd_settings/resolutions/resolution[width=3440 and height=1440 and refresh_rate=60]").Count != 1)
            throw new Exception("Missing custom mode in MttVDD settings");
        foreach (string invalid in new[] { "", "0", "99999", "abc", "-960", "2.5" })
        {
            panel.PixelsWide.Text = invalid;
            panel.Refresh();
            if (panel.Apply.IsEnabled) throw new Exception("Invalid width allowed: " + invalid);
        }
        panel.PixelsWide.Text = "8192";
        panel.PixelsHigh.Text = "8192";
        if (panel.Apply.IsEnabled) throw new Exception("Excessive pixel count allowed");
        panel.PixelsWide.Text = "1080";
        panel.PixelsHigh.Text = "1920";
        if (!panel.Apply.IsEnabled) throw new Exception("Portrait mode rejected");
        Console.WriteLine("OK custom, portrait, invalid input and driver XML");
        saved = null;
        CheckPresets(panel, root, ref saved);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr kind, IntPtr image);

    private static void CheckCaption()
    {
        var window = new Window { Title = "MonitorFallback", ResizeMode = ResizeMode.CanMinimize };
        window.SourceInitialized += delegate { Panel.StyleCaption(window); };
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        if ((GetWindowLong(hwnd, -20) & 1) == 0 ||
            SendMessage(hwnd, 0x7f, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero ||
            SendMessage(hwnd, 0x7f, new IntPtr(1), IntPtr.Zero) != IntPtr.Zero)
            throw new Exception("Native caption still has an icon");
        window.Close();
        Console.WriteLine("OK native caption without icon");
    }

    private static void SavePreview(FrameworkElement root, string path)
    {
        double width = root.ActualWidth;
        var bitmap = new RenderTargetBitmap((int)width * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) png.Save(file);
    }

    private static void CheckPresets(Panel panel, FrameworkElement root, ref Resolution saved)
    {
        foreach (var option in panel.Options)
        {
            if (string.IsNullOrEmpty(AutomationProperties.GetName(option)))
                throw new Exception("Missing resolution label");
            if (!option.IsEnabled) continue;
            var peer = new RadioButtonAutomationPeer(option);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            var apply = new ButtonAutomationPeer(panel.Apply);
            ((IInvokeProvider)apply.GetPattern(PatternInterface.Invoke)).Invoke();
            root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
            if (option.IsChecked != true || saved != Resolution.Presets[Array.IndexOf(panel.Options, option)])
                throw new Exception("UI selection failed");
            Console.WriteLine("OK " + saved.Key);
        }
        if (saved == null) throw new Exception("No available display modes");
    }
}
