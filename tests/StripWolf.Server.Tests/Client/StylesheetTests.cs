namespace StripWolf.Server.Tests.Client;

/// <summary>
/// The browser client's stylesheet is well formed: one missing closing brace (a merge once dropped one) silently moves every rule
/// after it into the media query before it, so those rules only work on phones.
/// </summary>
public class StylesheetTests
{
    [Fact]
    public void Every_block_of_app_css_is_closed()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        var css = File.ReadAllText(Path.Combine(folder.FullName, "src", "StripWolf.Server.Client", "wwwroot", "css", "app.css"));
        var depth = 0;
        var line = 1;
        var inComment = false;
        for (var i = 0; i < css.Length; i++)
        {
            if (inComment)
            {
                if (css[i] == '*' && i + 1 < css.Length && css[i + 1] == '/')
                {
                    inComment = false;
                    i++;
                }
            }
            else if (css[i] == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                // a comment at the top level is where a new section starts: nothing may still be open there
                Assert.True(depth == 0 || !StartsLine(css, i), $"app.css line {line}: a section comment inside an open block (a '}}' is missing above)");
                inComment = true;
                i++;
            }
            else if (css[i] == '{')
            {
                depth++;
            }
            else if (css[i] == '}')
            {
                depth--;
                Assert.True(depth >= 0, $"app.css line {line}: '}}' without an open block");
            }
            if (css[i] == '\n')
            {
                line++;
            }
        }
        Assert.Equal(0, depth);
    }

    private static bool StartsLine(string text, int index) => index == 0 || text[index - 1] == '\n';
}
