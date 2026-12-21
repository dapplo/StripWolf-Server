using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The Settings page shows the server's setting groups in a few tabs and finds a setting in any of them</summary>
public class SettingsTabsTests
{
    [Fact]
    public void Every_setting_group_has_its_own_place_and_every_tab_has_settings()
    {
        var groups = ServerSettingDefinitions.All.Select(definition => definition.Group).Distinct().ToList();
        // a new group must be placed on purpose: only the known server groups fall into the Server tab
        string[] serverGroups = [ServerSettingDefinitions.Memory, ServerSettingDefinitions.Temperature, ServerSettingDefinitions.Updates];
        foreach (var group in groups.Where(group => SettingsTabs.Of(group) == SettingsTabs.Server))
        {
            Assert.Contains(group, serverGroups);
        }
        Assert.Equal(SettingsTabs.All.Order(), groups.Select(SettingsTabs.Of).Distinct().Order());
    }

    [Theory]
    [InlineData(null, SettingsTabs.Scanning)]
    [InlineData("", SettingsTabs.Scanning)]
    [InlineData("Database", SettingsTabs.Database)]
    [InlineData("catalogues", SettingsTabs.Catalogues)]
    [InlineData("<script>", SettingsTabs.Scanning)]
    public void The_address_names_the_tab(string? tab, string expected) => Assert.Equal(expected, SettingsTabs.Parse(tab));

    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("metron", true)]
    [InlineData("METRON key", true)]
    [InlineData("metron password", false)]
    [InlineData("StripWolf__IsbnLookup", true)]
    public void Every_word_must_be_found(string search, bool matches) =>
        Assert.Equal(matches, SettingsTabs.Matches(search, "Metron API key", "Your own key", "StripWolf__IsbnLookup__MetronKey"));
}
