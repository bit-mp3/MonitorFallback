using System;
using Microsoft.Win32;
using System.Globalization;

internal sealed class Resolution
{
    internal static readonly Resolution[] Presets = {
        new Resolution(1280, 720, "HD"),
        new Resolution(1920, 1080, "Full HD"),
        new Resolution(2560, 1440, "QHD"),
        new Resolution(3840, 2160, "4K UHD")
    };
    internal readonly uint Width, Height;
    internal readonly string Label;
    internal string Key { get { return Width + "x" + Height; } }
    internal string Dimensions { get { return Width + " × " + Height; } }
    private const string Settings = @"Software\MonitorFallback";

    private Resolution(uint width, uint height, string label)
    {
        Width = width;
        Height = height;
        Label = label;
    }

    internal bool IsCustom { get { return Label == null; } }

    internal static Resolution FromInput(string width, string height)
    {
        uint w, h;
        if (!uint.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out w) ||
            !uint.TryParse(height, NumberStyles.None, CultureInfo.InvariantCulture, out h) ||
            w < 480 || h < 480 || w > 8192 || h > 8192 || (long)w * h > 7680L * 4320)
            return null;
        return Array.Find(Presets, r => r.Width == w && r.Height == h) ?? new Resolution(w, h, null);
    }

    internal static Resolution Parse(string text)
    {
        string[] parts = (text ?? "").Split('x');
        var parsed = parts.Length == 2 ? FromInput(parts[0], parts[1]) : null;
        return parsed ?? Presets[2];
    }

    internal static Resolution Load()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Settings))
            return Parse(key == null ? null : key.GetValue("Resolution") as string);
    }

    internal void Save()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Settings))
            key.SetValue("Resolution", Key, RegistryValueKind.String);
    }
}
