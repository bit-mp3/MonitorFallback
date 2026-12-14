using System;
using Microsoft.Win32;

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

    internal static Resolution Parse(string text)
    {
        return Array.Find(Presets, r => r.Key == text) ?? Presets[2];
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
