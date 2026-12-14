using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

internal sealed class Language
{
    internal static readonly Language[] All = {
        new Language("de"), new Language("en"), new Language("es"),
        new Language("fr"), new Language("it"), new Language("pl"),
        new Language("pt"), new Language("ru"), new Language("tr"), new Language("uk")
    };

    private const string Settings = @"Software\MonitorFallback";
    private readonly Dictionary<string, string> strings = new Dictionary<string, string>();
    internal readonly string Code;

    private Language(string code)
    {
        Code = code;
        using (var stream = typeof(Language).Assembly.GetManifestResourceStream("Languages." + code + ".txt"))
        using (var reader = new StreamReader(stream))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                int separator = line.IndexOf('=');
                if (separator <= 0 || separator == line.Length - 1)
                    throw new InvalidDataException("Invalid translation in " + code);
                strings.Add(line.Substring(0, separator), line.Substring(separator + 1));
            }
        }
    }

    public override string ToString() { return this["Name"]; }
    internal string this[string key] { get { return strings[key]; } }

    internal static Language Resolve(string saved, CultureInfo system)
    {
        return Array.Find(All, item => item.Code == saved)
            ?? Array.Find(All, item => item.Code == system.TwoLetterISOLanguageName)
            ?? Array.Find(All, item => item.Code == "en");
    }

    internal static Language Load()
    {
        string saved = null;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Settings))
                if (key != null) saved = key.GetValue("Language") as string;
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        catch (IOException) { }
        return Resolve(saved, CultureInfo.CurrentUICulture);
    }

    internal void Save()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Settings))
            key.SetValue("Language", Code, RegistryValueKind.String);
    }

    internal void Validate()
    {
        var english = Array.Find(All, item => item.Code == "en");
        foreach (var pair in english.strings)
        {
            string value = this[pair.Key];
            if (string.IsNullOrWhiteSpace(value) || pair.Value.Contains("{0}") != value.Contains("{0}"))
                throw new InvalidDataException(Code + ": " + pair.Key);
            string.Format(value, "3440 × 1440");
        }
    }
}
