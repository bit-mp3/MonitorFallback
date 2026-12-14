using System;
using System.IO;
using System.Xml;
using Microsoft.Win32;

internal static class DriverModes
{
    private const string DriverKey = @"SOFTWARE\MikeTheTech\VirtualDisplayDriver";
    private const string DefaultFolder = @"C:\VirtualDisplayDriver";
    private const string FileName = "vdd_settings.xml";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MonitorFallback.Modes");

    internal static bool CanConfigure()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(DriverKey))
        {
            string path = key == null ? null : key.GetValue("VDDPATH") as string;
            if (!string.IsNullOrEmpty(path) && !string.Equals(path, Folder, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrEmpty(path) && Directory.Exists(DefaultFolder)) return false;
        }
        return true;
    }

    // Only the elevated worker writes the driver file. Never follow a user-supplied path.
    internal static bool Prepare(Resolution requested)
    {
        if (!requested.IsCustom) return true;
        if (!CanConfigure()) return false;
        var dir = Directory.CreateDirectory(Folder);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        string file = Path.Combine(Folder, FileName);
        if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            return false;
        string xml = Generate(requested);
        if (!File.Exists(file) || File.ReadAllText(file) != xml)
        {
            string temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(temp, xml);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
        using (var key = Registry.LocalMachine.CreateSubKey(DriverKey))
        {
            if (!string.Equals(key.GetValue("VDDPATH") as string, Folder, StringComparison.OrdinalIgnoreCase))
                key.SetValue("VDDPATH", Folder, RegistryValueKind.String);
        }
        return true;
    }

    internal static string Generate(Resolution requested)
    {
        var buffer = new System.Text.StringBuilder();
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true };
        using (var xml = XmlWriter.Create(buffer, settings))
        {
            xml.WriteStartElement("vdd_settings");
            xml.WriteStartElement("monitors");
            xml.WriteElementString("count", "1");
            xml.WriteEndElement();
            xml.WriteStartElement("gpu");
            xml.WriteElementString("friendlyname", "default");
            xml.WriteEndElement();
            xml.WriteStartElement("resolutions");
            // Mirror the bundled driver's built-in modes, including its 720p refresh rates.
            foreach (string key in new[] { "800x600", "1280x720", "1366x768", "1920x1080", "2560x1440", "3840x2160" })
            {
                var mode = Resolution.Parse(key);
                foreach (int hz in new[] { 30, 60, 90, key == "1280x720" ? 130 : 120, 144, 165 })
                    WriteMode(xml, mode, hz);
            }
            if (requested.IsCustom && requested.Key != "800x600" && requested.Key != "1366x768")
                WriteMode(xml, requested, 60);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return buffer.ToString();
    }

    private static void WriteMode(XmlWriter xml, Resolution mode, int hz)
    {
        xml.WriteStartElement("resolution");
        xml.WriteElementString("width", mode.Width.ToString());
        xml.WriteElementString("height", mode.Height.ToString());
        xml.WriteElementString("refresh_rate", hz.ToString());
        xml.WriteEndElement();
    }
}
