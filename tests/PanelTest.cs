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
        new Application();
        Resolution saved = null;
        var panel = new Panel(Resolution.Presets[2], value => saved = value);
        var root = panel.Root;
        double width = 680;
        root.Measure(new Size(width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)width * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(args[0])) png.Save(file);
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
