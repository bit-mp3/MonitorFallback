using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class DisplayTopology
{
    private const uint AllPaths = 1;
    private const uint ActivePaths = 2;
    private const uint Active = 1;
    private const uint UnspecifiedMode = uint.MaxValue;
    private const uint UseSupplied = 0x20;
    private const uint Validate = 0x40;
    private const uint Apply = 0x80;
    private const uint AllowChanges = 0x400;
    private const int InsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Source
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Target
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling;
        public uint RefreshNumerator, RefreshDenominator, ScanlineOrdering, Available, Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Path
    {
        public Source Source;
        public Target Target;
        public uint Flags;
    }

    // Native DISPLAYCONFIG_MODE_INFO contains a 48-byte mode union after its 16-byte header.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(28)] public int SourceX;
        [FieldOffset(32)] public int SourceY;
        [FieldOffset(56)] private ulong targetModeTail;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public uint Type, Size;
        public Luid Adapter;
        public uint Id, Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    internal static bool IsPhysical(string devicePath)
    {
        return devicePath.StartsWith(@"\\?\DISPLAY#", StringComparison.OrdinalIgnoreCase)
            && !IsVirtual(devicePath);
    }

    internal static bool IsVirtual(string devicePath)
    {
        return devicePath.StartsWith(@"\\?\DISPLAY#MTT1337#", StringComparison.OrdinalIgnoreCase);
    }

    private static string DevicePath(Target target)
    {
        var name = new TargetName
        {
            Type = 2,
            Size = (uint)Marshal.SizeOf(typeof(TargetName)),
            Adapter = target.Adapter,
            Id = target.Id
        };
        return DisplayConfigGetDeviceInfo(ref name) == 0 ? name.DevicePath ?? "" : "";
    }

    private static Path[] Query(uint flags, out ModeInfo[] modes)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint pathCount, modeCount;
            Check(GetDisplayConfigBufferSizes(flags, out pathCount, out modeCount), "Read display count");
            var paths = new Path[pathCount];
            modes = new ModeInfo[modeCount];
            int result = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == InsufficientBuffer) continue;
            Check(result, "Read display topology");
            Array.Resize(ref paths, (int)pathCount);
            Array.Resize(ref modes, (int)modeCount);
            return paths;
        }

        throw new Win32Exception(InsufficientBuffer, "Display topology is changing");
    }

    // QDC_ALL_PATHS can contain several sources for the same monitor.
    internal static int PhysicalCount()
    {
        ModeInfo[] modes;
        var devices = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Path path in Query(AllPaths, out modes))
        {
            if (path.Target.Available == 0) continue;
            string id = DevicePath(path.Target);
            if (string.IsNullOrEmpty(id))
                throw new InvalidOperationException("Windows обновляет список экранов.");
            if (IsPhysical(id)) devices.Add(id);
        }
        return devices.Count;
    }

    internal static bool PhysicalOnly()
    {
        ModeInfo[] modes;
        Path[] paths = Query(ActivePaths, out modes);
        return paths.Length > 0 && Array.TrueForAll(paths, p => IsAvailableMonitor(p, IsPhysical));
    }

    internal static bool VirtualActive()
    {
        ModeInfo[] modes;
        foreach (Path path in Query(ActivePaths, out modes))
        {
            if (IsAvailableMonitor(path, IsVirtual)) return true;
        }
        return false;
    }

    private static bool IsAvailableMonitor(Path path, Func<string, bool> matches)
    {
        return path.Target.Available != 0 && matches(DevicePath(path.Target));
    }

    internal static bool SelectPhysical(bool apply)
    {
        return SelectMonitor(IsPhysical, "physical display", apply);
    }

    internal static bool SelectVirtual(bool apply)
    {
        return SelectMonitor(IsVirtual, "virtual monitor", apply);
    }

    private static bool SelectMonitor(Func<string, bool> matches, string label, bool apply)
    {
        ModeInfo[] modes;
        Path[] paths = Query(AllPaths, out modes);
        Path? desired = null;
        foreach (Path path in paths)
        {
            bool active = (path.Flags & Active) != 0;
            if (path.Target.Available == 0 || (!active && desired.HasValue)) continue;

            string devicePath = DevicePath(path.Target);
            if (active && !IsPhysical(devicePath) && !IsVirtual(devicePath)) return false;
            if (active && IsPhysical(devicePath) && !matches(devicePath)) return false;
            if (!desired.HasValue && matches(devicePath)) desired = path;
        }

        if (!desired.HasValue) return false;

        int expectedPhysical = IsVirtual(DevicePath(desired.Value.Target)) ? 0 : 1;
        if (apply && PhysicalCount() != expectedPhysical)
            return false;
        var selected = desired.Value;
        // Keep the active mode and move its origin to (0,0) when it was extended.
        ModeInfo[] selectedModes = null;
        if ((selected.Flags & Active) != 0 &&
            selected.Source.ModeIndex < modes.Length && modes[selected.Source.ModeIndex].Type == 1 &&
            selected.Target.ModeIndex < modes.Length && modes[selected.Target.ModeIndex].Type == 2)
        {
            var source = modes[selected.Source.ModeIndex];
            source.SourceX = 0;
            source.SourceY = 0;
            selectedModes = new[] { source, modes[selected.Target.ModeIndex] };
            selected.Source.ModeIndex = 0;
            selected.Target.ModeIndex = 1;
        }
        else
        {
            selected.Source.ModeIndex = UnspecifiedMode;
            selected.Target.ModeIndex = UnspecifiedMode;
        }

        selected.Flags |= Active;
        var selectedPaths = new[] { selected };
        uint flags = UseSupplied | AllowChanges;
        uint modeCount = selectedModes == null ? 0 : (uint)selectedModes.Length;
        Check(SetDisplayConfig(1, selectedPaths, modeCount, selectedModes, flags | Validate),
            "Validate topology for " + label);
        if (apply)
            Check(SetDisplayConfig(1, selectedPaths, modeCount, selectedModes, flags | Apply),
                "Switch desktop to " + label);
        return true;
    }

    private static void Check(int result, string action)
    {
        if (result != 0)
            throw new Win32Exception(result, action + ": " + new Win32Exception(result).Message);
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] Path[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);
    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint pathCount, [In] Path[] paths, uint modeCount,
        [In] ModeInfo[] modes, uint flags);
}
