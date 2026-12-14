using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class DisplayDevices
{
    internal const string DriverHardwareId = @"ROOT\MttVDD";
    private const uint HasProblem = 0x400;
    private const uint Started = 8;
    private const uint Disabled = 22;
    private const uint Attached = 1;
    private const uint DisplayFields = 0x00400000 | 0x00200000 | 0x00100000 | 0x00080000 | 0x00040000 | 0x20;
    private const uint PersistDisable = 8;
    private static Guid DisplayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly IntPtr InvalidHandle = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public int Size;
        public Guid Class;
        public uint Node;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Display
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;

        public static Display Empty()
        {
            return new Display { Size = Marshal.SizeOf(typeof(Display)) };
        }
    }

    // DEVMODEW display members and offsets from wingdi.h.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(168)] public uint Bits;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(180)] public uint Flags;
        [FieldOffset(184)] public uint Hz;

        public static Mode Empty() { return new Mode { Size = 220 }; }
        public bool Matches(Resolution requested)
        {
            return Width == requested.Width && Height == requested.Height && Hz == 60 && Bits == 32;
        }
    }

    private static DeviceInfo EmptyDevice()
    {
        return new DeviceInfo { Size = Marshal.SizeOf(typeof(DeviceInfo)) };
    }

    internal static uint? FindDriver()
    {
        IntPtr set = SetupDiGetClassDevsW(ref DisplayClass, null, IntPtr.Zero, 2);
        CheckSetup(set != InvalidHandle);
        try
        {
            uint? found = null;
            for (uint i = 0; ; i++)
            {
                var device = EmptyDevice();
                if (!SetupDiEnumDeviceInfo(set, i, ref device))
                {
                    if (Marshal.GetLastWin32Error() != 259) CheckSetup(false);
                    return found;
                }

                uint type, needed;
                byte[] hardwareIds = new byte[8192];
                if (!SetupDiGetDeviceRegistryPropertyW(set, ref device, 1, out type,
                        hardwareIds, (uint)hardwareIds.Length, out needed))
                {
                    if (Marshal.GetLastWin32Error() == 13) continue;
                    CheckSetup(false);
                }

                if (!MatchesDriver(Encoding.Unicode.GetString(hardwareIds, 0, (int)needed))) continue;
                if (found.HasValue) throw new InvalidOperationException("Multiple MttVDD devices are installed.");
                found = device.Node;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    internal static bool MatchesDriver(string hardwareIds)
    {
        foreach (string id in hardwareIds.Split('\0'))
        {
            if (string.Equals(id, DriverHardwareId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, "MttVDD", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool DriverEnabled(uint node)
    {
        uint status, problem;
        CheckConfig(CM_Get_DevNode_Status(out status, out problem, node, 0), "Read virtual driver status");
        if ((status & HasProblem) == 0) return (status & Started) != 0;
        if (problem == Disabled) return false;
        throw new InvalidOperationException("Virtual driver PnP problem code: " + problem);
    }

    internal static void SetDriver(uint node, bool enabled)
    {
        CheckConfig(enabled ? CM_Enable_DevNode(node, 0) : CM_Disable_DevNode(node, PersistDisable),
            enabled ? "Enable virtual driver" : "Disable virtual driver");
    }

    private static string VirtualAdapter()
    {
        for (uint i = 0; ; i++)
        {
            var adapter = Display.Empty();
            if (!EnumDisplayDevices(null, i, ref adapter, 0)) return null;
            if ((adapter.Flags & Attached) == 0) continue;
            if (!string.Equals(adapter.Description, "Virtual Display Driver", StringComparison.OrdinalIgnoreCase)
                && !MatchesDriver(adapter.Id)) continue;
            var monitor = Display.Empty();
            if (EnumDisplayDevices(adapter.Name, 0, ref monitor, 0) &&
                monitor.Id.StartsWith(@"MONITOR\MTT1337\", StringComparison.OrdinalIgnoreCase))
                return adapter.Name;
        }
    }

    internal static string CurrentPrimaryMode()
    {
        var mode = Mode.Empty();
        if (!EnumDisplaySettings(null, -1, ref mode)) return "Нет сигнала";
        return mode.Width + " × " + mode.Height + "  ·  " + mode.Hz + " Гц";
    }

    internal static string CurrentVirtualMode()
    {
        string name = VirtualAdapter();
        var mode = Mode.Empty();
        if (name == null || !EnumDisplaySettings(name, -1, ref mode)) return null;
        return mode.Width + " × " + mode.Height + "  ·  " + mode.Hz + " Гц";
    }

    internal static bool TryMode(Resolution requested, bool apply)
    {
        string name = VirtualAdapter();
        var current = Mode.Empty();
        if (name == null || !EnumDisplaySettings(name, -1, ref current)) return false;
        if (current.Matches(requested)) return true;

        for (int j = 0; ; j++)
        {
            var mode = Mode.Empty();
            if (!EnumDisplaySettings(name, j, ref mode)) return false;
            if (!mode.Matches(requested)) continue;
            mode.Fields = DisplayFields;
            mode.X = current.X;
            mode.Y = current.Y;
            if (ChangeDisplaySettingsEx(name, ref mode, IntPtr.Zero, 2, IntPtr.Zero) != 0) return false;
            if (!apply) return true;
            if (DisplayTopology.PhysicalCount() != 0) return false;
            int result = ChangeDisplaySettingsEx(name, ref mode, IntPtr.Zero, 0, IntPtr.Zero);
            if (result != 0) throw new InvalidOperationException("Windows отклонила смену режима (" + result + ").");
            return EnumDisplaySettings(name, -1, ref current) && current.Matches(requested);
        }
    }

    internal static void Install(string inf)
    {
        if (FindDriver().HasValue) return;
        IntPtr set = SetupDiCreateDeviceInfoList(ref DisplayClass, IntPtr.Zero);
        CheckSetup(set != InvalidHandle);
        try
        {
            var device = EmptyDevice();
            CheckSetup(SetupDiCreateDeviceInfoW(set, "Display", ref DisplayClass, null, IntPtr.Zero, 1, ref device));
            byte[] ids = Encoding.Unicode.GetBytes(DriverHardwareId + "\0\0");
            CheckSetup(SetupDiSetDeviceRegistryPropertyW(set, ref device, 1, ids, (uint)ids.Length));
            CheckSetup(SetupDiCallClassInstaller(0x19, set, ref device));
            try
            {
                bool reboot;
                CheckSetup(UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, DriverHardwareId, inf, 0, out reboot));
                if (reboot) Console.WriteLine("Windows requested a restart.");
            }
            catch
            {
                SetupDiCallClassInstaller(5, set, ref device);
                throw;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static void CheckSetup(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static void CheckConfig(uint result, string operation)
    {
        if (result != 0) throw new InvalidOperationException(operation + ": CONFIGRET 0x" + result.ToString("X"));
    }

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Enable_DevNode(uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Disable_DevNode(uint node, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid deviceClass, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DeviceInfo data, uint property,
        out uint type, byte[] buffer, uint bufferSize, out uint needed);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid deviceClass, IntPtr parent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string deviceName, ref Guid deviceClass,
        string description, IntPtr parent, uint flags, ref DeviceInfo data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DeviceInfo data, uint property,
        byte[] buffer, uint bufferSize);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref DeviceInfo data);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr parent, string hardwareId, string inf,
        uint flags, [MarshalAs(UnmanagedType.Bool)] out bool reboot);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref Display display, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref Mode mode, IntPtr window, uint flags, IntPtr data);
}
