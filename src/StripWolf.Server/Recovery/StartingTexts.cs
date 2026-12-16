namespace StripWolf.Server.Recovery;

/// <summary>
/// The texts of the starting page (<see cref="StartingHost"/>) in the browser UI's languages (English, German, Dutch). It is served
/// before the real server (and its Blazor client) runs, so it carries its own texts; the language follows the browser.
/// </summary>
public static class StartingTexts
{
    public static readonly string[] Keys =
    [
        "Title", "Wait", "Since", "Step_Preparing", "Step_Checking", "Step_Restoring", "Step_BackingUp", "Step_Opening",
    ];

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server is starting",
        ["Wait"] = "Please wait a moment. This page opens StripWolf by itself as soon as the server is ready.",
        ["Since"] = "Starting for {0}",
        ["Step_Preparing"] = "Getting ready…",
        ["Step_Checking"] = "Checking the database…",
        ["Step_Restoring"] = "Restoring a backup…",
        ["Step_BackingUp"] = "Backing up the database before the update…",
        ["Step_Opening"] = "Opening the database…",
    };

    private static readonly Dictionary<string, string> German = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server startet",
        ["Wait"] = "Bitte einen Moment Geduld. Diese Seite öffnet StripWolf von selbst, sobald der Server bereit ist.",
        ["Since"] = "Startet seit {0}",
        ["Step_Preparing"] = "Wird vorbereitet…",
        ["Step_Checking"] = "Die Datenbank wird geprüft…",
        ["Step_Restoring"] = "Eine Sicherung wird wiederhergestellt…",
        ["Step_BackingUp"] = "Die Datenbank wird vor dem Update gesichert…",
        ["Step_Opening"] = "Die Datenbank wird geöffnet…",
    };

    private static readonly Dictionary<string, string> Dutch = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server start",
        ["Wait"] = "Even geduld. Deze pagina opent StripWolf vanzelf zodra de server klaar is.",
        ["Since"] = "Bezig met starten sinds {0}",
        ["Step_Preparing"] = "Bezig met voorbereiden…",
        ["Step_Checking"] = "De database wordt gecontroleerd…",
        ["Step_Restoring"] = "Een back-up wordt teruggezet…",
        ["Step_BackingUp"] = "Er wordt een back-up van de database gemaakt voor de update…",
        ["Step_Opening"] = "De database wordt geopend…",
    };

    /// <summary>The texts for the first supported language in an Accept-Language header (English when none matches)</summary>
    public static IReadOnlyDictionary<string, string> For(string? acceptLanguage) =>
        RecoveryTexts.Language(RecoveryTexts.For(acceptLanguage)) switch
        {
            "de" => German,
            "nl" => Dutch,
            _ => English,
        };

    /// <summary>The language code of a text table</summary>
    public static string Language(IReadOnlyDictionary<string, string> texts) =>
        ReferenceEquals(texts, German) ? "de" : ReferenceEquals(texts, Dutch) ? "nl" : "en";

    /// <summary>For the tests: every language with its table</summary>
    public static IEnumerable<(string Language, IReadOnlyDictionary<string, string> Texts)> All =>
        [("en", English), ("de", German), ("nl", Dutch)];
}
