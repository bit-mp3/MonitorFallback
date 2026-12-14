using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;

internal static class Program
{
    private const int DebounceSamples = 2;

    private enum Action
    {
        None,
        EnableVirtual,
        SetVirtualMode,
        RestorePhysical,
        DisableVirtual
    }

    private static int Main(string[] args) { return Run(args); }

    internal static int Run(string[] args)
    {
        bool background = args.Length == 1 && args[0] == "--background";
        try
        {
            if (args.Length == 1 && args[0] == "--check")
            {
                Check();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--test")
            {
                TestSwitching();
                CheckDriverFiles();
                Check();
                return 0;
            }
            if (!background && (args.Length != 1 || args[0] != "--run"))
                throw new ArgumentException("Usage: MonitorFallback.Background.exe --background | --run | --check | --test");
            if (!IsAdministrator())
                throw new InvalidOperationException("Для переключения драйвера нужны права администратора.");

            using (var instance = new Mutex(false, @"Local\MonitorFallback.Worker"))
            {
                try
                {
                    if (!instance.WaitOne(0))
                    {
                        Console.WriteLine("Программа уже запущена в этом сеансе Windows.");
                        return 0;
                    }
                }
                catch (AbandonedMutexException) { }
                try
                {
                    if (background) ConfigureBackgroundLog();
                    Console.WriteLine("MonitorFallback 2.2.1");
                    if (!DisplayDevices.FindDriver().HasValue)
                    {
                        Console.WriteLine("Устанавливаю подписанный драйвер виртуального монитора.");
                        DisplayDevices.Install(CheckDriverFiles());
                    }

                    Watch(background);
                }
                finally { instance.ReleaseMutex(); }
            }

            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void ConfigureBackgroundLog()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorFallback");
        Directory.CreateDirectory(directory);
        var log = new StreamWriter(Path.Combine(directory, "monitor.log"), false,
            new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(log);
        Console.SetError(log);
    }

    private static void Check()
    {
        Console.WriteLine("Physical displays: " + DisplayTopology.PhysicalCount());
        string current = DisplayDevices.CurrentVirtualMode();
        Console.WriteLine("Virtual mode: " + (current == null ? "" : current + " Hz"));
        Console.WriteLine("Preferred mode: " + Resolution.Load().Key);
        if (DisplayTopology.VirtualActive())
            foreach (var preset in Resolution.Presets)
                Console.WriteLine(preset.Key + " @ 60 Hz: " + DisplayDevices.TryMode(preset, false));
        uint? driver = DisplayDevices.FindDriver();
        Console.WriteLine("Virtual driver: " + (!driver.HasValue ? "not installed" :
            DisplayDevices.DriverEnabled(driver.Value) ? "enabled" : "disabled"));
    }

    private static string CheckDriverFiles()
    {
        string driverDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "driver");
        CheckHash(Path.Combine(driverDir, "MttVDD.inf"), "550D211FE481E74DFE3F9D724ED78BE48B3A9113405965D683D9373E8D672F5D");
        CheckHash(Path.Combine(driverDir, "MttVDD.dll"), "C9CA837F57A98FBD43BC416A7F535A95843626E7759EAF85CF0CD7CE334DBB05");
        CheckHash(Path.Combine(driverDir, "mttvdd.cat"), "08A0093FC9B2E32B287A6F8A77CA4DE0A31830D29FC33D2B13A918DC859468F6");
        return Path.Combine(driverDir, "MttVDD.inf");
    }

    private static void CheckHash(string path, string expected)
    {
        using (var sha = SHA256.Create())
        using (var file = File.OpenRead(path))
        {
            if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != expected)
                throw new InvalidDataException("Пакет драйвера повреждён: " + Path.GetFileName(path));
        }
    }

    private static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static Action NextAction(int samples, bool physicalPresent, bool physicalOnly, bool virtualEnabled)
    {
        if (samples < DebounceSamples) return Action.None;
        if (!physicalPresent) return virtualEnabled ? Action.SetVirtualMode : Action.EnableVirtual;
        if (virtualEnabled) return physicalOnly ? Action.DisableVirtual : Action.RestorePhysical;
        return Action.None;
    }

    private static void Watch(bool background)
    {
        using (var stop = new ManualResetEvent(false))
        {
            ConsoleCancelEventHandler cancel = (sender, eventArgs) =>
            {
                eventArgs.Cancel = true;
                stop.Set();
            };
            if (!background) Console.CancelKeyPress += cancel;
            try
            {
                bool? previousPhysical = null;
                int samples = 0;
                string lastStatus = null;
                string preparedKey = null;
                DateTime retryAt = DateTime.MinValue;

                do
                {
                    try
                    {
                        int physicalCount = DisplayTopology.PhysicalCount();
                        bool physicalPresent = physicalCount > 0;
                        samples = previousPhysical == physicalPresent ? Math.Min(samples + 1, DebounceSamples) : 1;
                        previousPhysical = physicalPresent;
                        uint? driver = DisplayDevices.FindDriver();
                        if (!driver.HasValue) throw new InvalidOperationException("Windows ещё не видит виртуальный драйвер.");
                        bool enabled = DisplayDevices.DriverEnabled(driver.Value);
                        var resolution = Resolution.Load();
                        if (resolution.IsCustom && preparedKey != resolution.Key &&
                            samples == DebounceSamples && DateTime.UtcNow >= retryAt)
                        {
                            try
                            {
                                if (DriverModes.Prepare(resolution)) preparedKey = resolution.Key;
                                else Status(ref lastStatus, "Сторонняя конфигурация MttVDD. Добавьте режим вручную.");
                            }
                            catch (Exception error)
                            {
                                Status(ref lastStatus, "Не удалось добавить режим. " + error.Message);
                            }
                            retryAt = preparedKey == resolution.Key ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(30);
                        }
                        switch (NextAction(samples, physicalPresent, physicalPresent && enabled && DisplayTopology.PhysicalOnly(), enabled))
                        {
                            case Action.EnableVirtual:
                                DisplayDevices.SetDriver(driver.Value, true);
                                Status(ref lastStatus, "Основной экран отключён. Включаю виртуальный монитор.");
                                break;
                            case Action.RestorePhysical:
                                if (physicalCount == 1 && DisplayTopology.SelectPhysical(true))
                                    Status(ref lastStatus, "Переключаю рабочий стол на основной экран.");
                                else
                                    Status(ref lastStatus, "Ожидаю один доступный физический экран.");
                                break;
                            case Action.DisableVirtual:
                                if (!DisplayTopology.PhysicalOnly()) break;
                                DisplayDevices.SetDriver(driver.Value, false);
                                Status(ref lastStatus, "Отключаю резервный монитор.");
                                break;
                            case Action.SetVirtualMode:
                                if (!DisplayTopology.VirtualActive())
                                {
                                    DisplayTopology.SelectVirtual(true);
                                    Status(ref lastStatus, "Жду активации резервного монитора.");
                                    break;
                                }
                                Status(ref lastStatus, DisplayDevices.TryMode(resolution, true)
                                    ? "Резервный экран активен. " + resolution.Dimensions + ", 60 Гц."
                                    : "Режим " + resolution.Dimensions + " недоступен. Выберите другое разрешение.");
                                break;
                            default:
                                if (samples == DebounceSamples && physicalPresent)
                                    Status(ref lastStatus, "Основной экран активен. Резервный монитор выключен.");
                                break;
                        }
                    }
                    catch (Exception error)
                    {
                        samples = 0;
                        Status(ref lastStatus, error.Message);
                    }
                }
                while (!stop.WaitOne(1000));
            }
            finally { if (!background) Console.CancelKeyPress -= cancel; }
        }
    }

    private static void Status(ref string lastStatus, string message)
    {
        if (lastStatus == message) return;
        lastStatus = message;
        Console.WriteLine("[{0:HH:mm:ss}] {1}", DateTime.Now, message);
    }

    private static void TestSwitching()
    {
        if (NextAction(1, false, false, false) != Action.None ||
            NextAction(2, false, false, false) != Action.EnableVirtual ||
            NextAction(2, false, false, true) != Action.SetVirtualMode ||
            NextAction(2, true, false, true) != Action.RestorePhysical ||
            NextAction(2, true, true, true) != Action.DisableVirtual ||
            NextAction(2, true, true, false) != Action.None ||
            !DisplayDevices.MatchesDriver("another\0root\\mttvdd\0\0") ||
            DisplayDevices.MatchesDriver("Root\\MttVDD2\0\0"))
            throw new InvalidOperationException("Switching test failed.");
        if (Resolution.Parse(null).Key != "2560x1440" || Resolution.Parse("invalid").Key != "2560x1440" ||
            !DisplayTopology.IsPhysical(@"\\?\DISPLAY#ABC1234#port") ||
            DisplayTopology.IsPhysical(@"\\?\DISPLAY#MTT1337#port") ||
            !DisplayTopology.IsVirtual(@"\\?\display#mtt1337#test"))
            throw new InvalidOperationException("Device classification or resolution test failed.");
        foreach (var preset in Resolution.Presets)
            if (Resolution.Parse(preset.Key) != preset) throw new InvalidOperationException("Invalid preset.");
        Console.WriteLine("Switching tests passed.");
    }
}
