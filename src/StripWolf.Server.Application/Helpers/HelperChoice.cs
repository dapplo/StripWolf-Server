namespace StripWolf.Server.Application.Helpers;

/// <summary>
/// Whether this installation helps another server instead of being one (docs/helpers.md): chosen on the first page in the browser,
/// kept as an empty file in the helper's data folder, read at every start.
/// </summary>
public sealed class HelperChoice(StripWolfOptions options)
{
    private const string FileName = "start-as-helper";

    /// <summary>Where a helper keeps its settings</summary>
    public string Folder { get; } = Path.Combine(options.DataPath, "helper");

    public bool IsHelper => File.Exists(Path.Combine(Folder, FileName));

    /// <summary>From the next start on this is a helper</summary>
    public void BeHelper()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, FileName), []);
    }

    /// <summary>From the next start on this is a server again</summary>
    public void BeServer() => File.Delete(Path.Combine(Folder, FileName));
}
