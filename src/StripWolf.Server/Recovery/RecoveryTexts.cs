namespace StripWolf.Server.Recovery;

/// <summary>
/// The texts of the recovery page in the browser UI's languages (English, German, Dutch). The page is served by the small recovery
/// server before the real one (and its Blazor client) starts, so it carries its own texts; the language follows the browser.
/// </summary>
public static class RecoveryTexts
{
    public static readonly string[] Keys =
    [
        "Title", "Missing", "Damaged", "Intro", "SignInIntro", "Code", "CodeHint", "OrAdmin", "Email", "Password", "SignIn", "WrongCode",
        "Problem", "Backups", "BackupFolder", "NoBackups", "Restore", "Recommended", "NewerServer", "Contents", "Upload", "UploadHint",
        "Uploading", "StartEmpty", "StartEmptyHint", "StartEmptyConfirm", "Restoring", "Starting", "Failed", "Reason_scheduled",
        "Reason_manual", "Reason_upgrade", "Reason_before-delete", "Reason_before-restore", "Reason_uploaded", "Lost",
    ];

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server: recovery",
        ["Missing"] = "The database is missing.",
        ["Damaged"] = "The database is damaged.",
        ["Intro"] = "The server did not start, so nothing gets lost or overwritten. Restore a backup and the server starts on it right away.",
        ["SignInIntro"] = "Sign in with the recovery code, or with the admin account of the container settings.",
        ["Code"] = "Recovery code",
        ["CodeHint"] = "The code is in the server log and in the file recovery-code.txt in the data folder.",
        ["OrAdmin"] = "or the admin of the container settings (StripWolf__AdminEmail, StripWolf__AdminPassword)",
        ["Email"] = "Email",
        ["Password"] = "Password",
        ["SignIn"] = "Sign in",
        ["WrongCode"] = "That did not work. Check the code or the admin account.",
        ["Problem"] = "What the check found",
        ["Backups"] = "Backups",
        ["BackupFolder"] = "Backup folder",
        ["NoBackups"] = "There are no backups in the backup folder. Upload a backup file, or start with an empty database.",
        ["Restore"] = "Restore",
        ["Recommended"] = "recommended",
        ["NewerServer"] = "made by a newer server: update this server first",
        ["Contents"] = "{0} books in {1} series, {2} users, {3} read progress entries",
        ["Upload"] = "Restore from a file",
        ["UploadHint"] = "A backup zip from another folder or a download. It is checked, stored in the backup folder and then shown above.",
        ["Uploading"] = "Uploading and checking…",
        ["StartEmpty"] = "Start with an empty database",
        ["StartEmptyHint"] = "Libraries, users, reading progress and all edits are gone. The old database files stay in the data folder.",
        ["StartEmptyConfirm"] = "Type EMPTY to confirm",
        ["Restoring"] = "Restoring. This takes a moment…",
        ["Starting"] = "Done. The server is starting…",
        ["Failed"] = "That did not work",
        ["Reason_scheduled"] = "scheduled",
        ["Reason_manual"] = "made by hand",
        ["Reason_upgrade"] = "before an upgrade",
        ["Reason_before-delete"] = "before a deletion",
        ["Reason_before-restore"] = "before a restore",
        ["Reason_uploaded"] = "uploaded",
        ["Lost"] = "Changes made after the backup are not in it. Apps load everything again, and the libraries are scanned for files added since.",
    };

    private static readonly Dictionary<string, string> German = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server: Wiederherstellung",
        ["Missing"] = "Die Datenbank fehlt.",
        ["Damaged"] = "Die Datenbank ist beschädigt.",
        ["Intro"] = "Der Server ist nicht gestartet, damit nichts verloren geht oder überschrieben wird. Stelle eine Sicherung wieder her, dann startet der Server sofort damit.",
        ["SignInIntro"] = "Melde dich mit dem Wiederherstellungscode an oder mit dem Admin-Konto aus den Container-Einstellungen.",
        ["Code"] = "Wiederherstellungscode",
        ["CodeHint"] = "Der Code steht im Server-Log und in der Datei recovery-code.txt im Datenordner.",
        ["OrAdmin"] = "oder der Admin aus den Container-Einstellungen (StripWolf__AdminEmail, StripWolf__AdminPassword)",
        ["Email"] = "E-Mail",
        ["Password"] = "Passwort",
        ["SignIn"] = "Anmelden",
        ["WrongCode"] = "Das hat nicht geklappt. Prüfe den Code oder das Admin-Konto.",
        ["Problem"] = "Was die Prüfung gefunden hat",
        ["Backups"] = "Sicherungen",
        ["BackupFolder"] = "Sicherungsordner",
        ["NoBackups"] = "Im Sicherungsordner liegen keine Sicherungen. Lade eine Sicherungsdatei hoch oder starte mit einer leeren Datenbank.",
        ["Restore"] = "Wiederherstellen",
        ["Recommended"] = "empfohlen",
        ["NewerServer"] = "von einem neueren Server: aktualisiere zuerst diesen Server",
        ["Contents"] = "{0} Bücher in {1} Serien, {2} Benutzer, {3} Lesestände",
        ["Upload"] = "Aus einer Datei wiederherstellen",
        ["UploadHint"] = "Eine Sicherungs-ZIP aus einem anderen Ordner oder einem Download. Sie wird geprüft, im Sicherungsordner abgelegt und dann oben angezeigt.",
        ["Uploading"] = "Wird hochgeladen und geprüft…",
        ["StartEmpty"] = "Mit leerer Datenbank starten",
        ["StartEmptyHint"] = "Bibliotheken, Benutzer, Lesestände und alle Bearbeitungen sind weg. Die alten Datenbankdateien bleiben im Datenordner.",
        ["StartEmptyConfirm"] = "Zur Bestätigung EMPTY eingeben",
        ["Restoring"] = "Wird wiederhergestellt. Das dauert einen Moment…",
        ["Starting"] = "Fertig. Der Server startet…",
        ["Failed"] = "Das hat nicht geklappt",
        ["Reason_scheduled"] = "geplant",
        ["Reason_manual"] = "von Hand",
        ["Reason_upgrade"] = "vor einem Update",
        ["Reason_before-delete"] = "vor einer Löschung",
        ["Reason_before-restore"] = "vor einer Wiederherstellung",
        ["Reason_uploaded"] = "hochgeladen",
        ["Lost"] = "Änderungen nach der Sicherung sind nicht enthalten. Apps laden alles neu, und die Bibliotheken werden nach seitdem hinzugekommenen Dateien durchsucht.",
    };

    private static readonly Dictionary<string, string> Dutch = new(StringComparer.Ordinal)
    {
        ["Title"] = "StripWolf Server: herstel",
        ["Missing"] = "De database ontbreekt.",
        ["Damaged"] = "De database is beschadigd.",
        ["Intro"] = "De server is niet gestart, zodat er niets verloren gaat of overschreven wordt. Zet een back-up terug en de server start er meteen mee.",
        ["SignInIntro"] = "Meld je aan met de herstelcode, of met het beheerdersaccount uit de containerinstellingen.",
        ["Code"] = "Herstelcode",
        ["CodeHint"] = "De code staat in het serverlog en in het bestand recovery-code.txt in de datamap.",
        ["OrAdmin"] = "of de beheerder uit de containerinstellingen (StripWolf__AdminEmail, StripWolf__AdminPassword)",
        ["Email"] = "E-mail",
        ["Password"] = "Wachtwoord",
        ["SignIn"] = "Aanmelden",
        ["WrongCode"] = "Dat lukte niet. Controleer de code of het beheerdersaccount.",
        ["Problem"] = "Wat de controle vond",
        ["Backups"] = "Back-ups",
        ["BackupFolder"] = "Back-upmap",
        ["NoBackups"] = "Er staan geen back-ups in de back-upmap. Upload een back-upbestand, of start met een lege database.",
        ["Restore"] = "Terugzetten",
        ["Recommended"] = "aanbevolen",
        ["NewerServer"] = "gemaakt door een nieuwere server: werk deze server eerst bij",
        ["Contents"] = "{0} boeken in {1} series, {2} gebruikers, {3} leesvoortgangen",
        ["Upload"] = "Terugzetten uit een bestand",
        ["UploadHint"] = "Een back-up-zip uit een andere map of een download. Hij wordt gecontroleerd, in de back-upmap gezet en daarna hierboven getoond.",
        ["Uploading"] = "Uploaden en controleren…",
        ["StartEmpty"] = "Starten met een lege database",
        ["StartEmptyHint"] = "Bibliotheken, gebruikers, leesvoortgang en alle bewerkingen zijn weg. De oude databasebestanden blijven in de datamap.",
        ["StartEmptyConfirm"] = "Typ EMPTY om te bevestigen",
        ["Restoring"] = "Bezig met terugzetten. Dit duurt even…",
        ["Starting"] = "Klaar. De server start…",
        ["Failed"] = "Dat lukte niet",
        ["Reason_scheduled"] = "gepland",
        ["Reason_manual"] = "met de hand",
        ["Reason_upgrade"] = "voor een update",
        ["Reason_before-delete"] = "voor een verwijdering",
        ["Reason_before-restore"] = "voor een herstel",
        ["Reason_uploaded"] = "geüpload",
        ["Lost"] = "Wijzigingen na de back-up zitten er niet in. Apps laden alles opnieuw, en de bibliotheken worden doorzocht op bestanden die er sindsdien bij kwamen.",
    };

    /// <summary>The texts for the first supported language in an Accept-Language header (English when none matches)</summary>
    public static IReadOnlyDictionary<string, string> For(string? acceptLanguage)
    {
        foreach (var part in (acceptLanguage ?? "").Split(','))
        {
            var tag = part.Split(';')[0].Trim();
            if (tag.StartsWith("de", StringComparison.OrdinalIgnoreCase))
            {
                return German;
            }
            if (tag.StartsWith("nl", StringComparison.OrdinalIgnoreCase))
            {
                return Dutch;
            }
            if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return English;
            }
        }
        return English;
    }

    /// <summary>The language code of a text table</summary>
    public static string Language(IReadOnlyDictionary<string, string> texts) =>
        ReferenceEquals(texts, German) ? "de" : ReferenceEquals(texts, Dutch) ? "nl" : "en";

    /// <summary>For the tests: every language with its table</summary>
    public static IEnumerable<(string Language, IReadOnlyDictionary<string, string> Texts)> All =>
        [("en", English), ("de", German), ("nl", Dutch)];
}
