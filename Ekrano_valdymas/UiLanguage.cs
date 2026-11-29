using System.IO;
using System.Text.Json;
using System.Windows;

namespace Ekrano_valdymas;

internal static class UiLanguage
{
    private static ResourceDictionary? active;
    internal static event EventHandler? Changed;
    internal static readonly string[] Codes = ["en", "lt", "ru", "de", "pl", "es"];
    internal static string Code { get; private set; } = "en";
    private static string Preference => Path.Combine(DiagnosticState.LocalApplicationData, "ui-language.txt");

    internal static System.Windows.Controls.MenuItem Menu(System.Windows.Controls.MenuItem item, string key)
    {
        item.SetResourceReference(System.Windows.Controls.MenuItem.HeaderProperty, key);
        return item;
    }

    internal static string Caption(string original) =>
        Application.Current.TryFindResource("Caption." + original) as string ?? original;

    internal static void Initialize()
    {
        if (active != null) return;
        string code = "en";
        try { if (File.Exists(Preference)) code = File.ReadAllText(Preference).Trim(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Apply(Codes.Contains(code) ? code : "en", false);
    }

    internal static void Apply(string code, bool save)
    {
        if (!Codes.Contains(code)) throw new ArgumentOutOfRangeException(nameof(code));
        using var catalog = typeof(UiLanguage).Assembly.GetManifestResourceStream("BlakiDeck.Ui." + code)
            ?? throw new InvalidDataException("Missing language catalog: " + code);
        var next = new ResourceDictionary();
        foreach (var entry in JsonSerializer.Deserialize<Dictionary<string, string>>(catalog)!)
            next.Add(entry.Key, entry.Value);
        if (save)
        {
            Directory.CreateDirectory(DiagnosticState.LocalApplicationData);
            string temporary = Preference + ".tmp";
            File.WriteAllText(temporary, code);
            File.Move(temporary, Preference, true);
        }
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (active == null) dictionaries.Add(next);
        else dictionaries[dictionaries.IndexOf(active)] = next;
        active = next;
        Code = code;
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
