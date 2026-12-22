using System.Text.RegularExpressions;

namespace StripWolf.Server.Tests.Client;

/// <summary>What the browser may fill in: saved logins only where a user signs in or sets a password, nothing in the settings forms</summary>
public partial class BrowserFillTests
{
    private static string ClientFolder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        return Path.Combine(folder.FullName, "src", "StripWolf.Server.Client");
    }

    [GeneratedRegex(@"<input\b[^>]*\btype=""password""[^>]*>")]
    private static partial Regex PasswordBox();

    [GeneratedRegex(@"<form\b[^>]*>")]
    private static partial Regex Form();

    [Fact]
    public void A_password_box_is_a_users_password_and_any_other_secret_a_SecretInput()
    {
        var boxes = Directory.EnumerateFiles(ClientFolder(), "*.razor", SearchOption.AllDirectories)
            .SelectMany(file => PasswordBox().Matches(File.ReadAllText(file)).Select(box => $"{Path.GetFileName(file)}: {box.Value}"))
            .ToList();

        Assert.NotEmpty(boxes);
        Assert.All(boxes, box => Assert.Matches(@"autocomplete=""(current|new)-password""", box));
    }

    [Theory]
    [InlineData("Pages/Admin/Settings.razor", "SaveAsync")]
    [InlineData("Components/LibraryViews/SyncView.razor", "SaveSettingsAsync")]
    [InlineData("Components/LibraryViews/ImportView.razor", "SaveFolderAsync")]
    [InlineData("Components/LibraryEditor.razor", "SaveAsync")]
    [InlineData("Components/RemoteServerEditor.razor", "SaveAsync")]
    [InlineData("Components/SyncRemoteEditor.razor", "SaveAsync")]
    public void A_settings_form_turns_the_browsers_suggestions_off(string file, string submit)
    {
        var form = Assert.Single(Form().Matches(File.ReadAllText(Path.Combine(ClientFolder(), file))), form => form.Value.Contains($"\"{submit}\"", StringComparison.Ordinal));

        Assert.Contains("autocomplete=\"off\"", form.Value, StringComparison.Ordinal);
    }
}
