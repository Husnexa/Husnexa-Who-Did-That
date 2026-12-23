using System.Globalization;
using System.Text.Json;

namespace WhoDidThat.Core;

/// <summary>The words of the app. English is the key and the fallback; other languages are JSON files beside this class.</summary>
public static class Words
{
    public static readonly (string Code, string Name)[] Languages = [("en", "English"), ("ur", "اردو"), ("ar", "العربية"),
        ("es", "Español"), ("pt", "Português"), ("fr", "Français"), ("de", "Deutsch"), ("zh", "中文"),
        ("ru", "Русский"), ("pl", "Polski"), ("tr", "Türkçe"), ("ja", "日本語"), ("ko", "한국어")];

    static Dictionary<string, string>? _map;
    public static string Language { get; private set; } = "en";
    public static bool IsRtl => Language is "ur" or "ar";

    /// <param name="language">Empty follows Windows.</param>
    public static void Use(string language)
    {
        if (language.Length == 0) language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (!Languages.Any(l => l.Code == language)) language = "en";
        _map = language == "en" ? null : Load(language);
        Language = language;
    }

    public static Dictionary<string, string> Load(string language)
    {
        using var stream = typeof(Words).Assembly.GetManifestResourceStream($"WhoDidThat.Core.Languages.{language}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    public static string T(string english) => _map != null && _map.TryGetValue(english, out var s) ? s : english;

    public static string T(string english, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, T(english), Array.ConvertAll(values, v => (object)Ltr(v.ToString() ?? "")));

    /// <summary>Keeps names and paths in their own order inside a right-to-left sentence.</summary>
    static string Ltr(string s) => IsRtl && s.Length > 0 && !s.Any(c => c is >= '\u0590' and <= '\u08FF') ? "\u2066" + s + "\u2069" : s;

    /// <summary>"made a sound" as a sentence of its own.</summary>
    public static string Sentence(string did) => Language switch
    {
        "en" => $"It {did}.",
        "ur" => did + "۔",
        "zh" or "ja" => did + "。",
        _ => char.ToUpper(did[0], CultureInfo.GetCultureInfo(Language)) + did[1..] + ".",
    };
}
