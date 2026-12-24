using System.Globalization;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>Editing a setting: "off" as a checkbox instead of a number, units people use, and errors that say what is allowed and why</summary>
public class SettingEditTests
{
    /// <summary>The UI language of this test only (the culture flows with the test, not to others that run at the same time)</summary>
    private static void Show(string language) =>
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);

    private static SettingEdit Edit(string key, string value)
    {
        var definition = ServerSettingDefinitions.Find(key)!;
        var kind = definition.Kind.ToString();
        return new SettingEdit(new ServerSettingDto(key, definition.Group, char.ToLowerInvariant(kind[0]) + kind[1..], "live", definition.Min, definition.Max, value, "default",
            value, false, value, value.Length > 0, false, null, definition.Off, definition.Proposal, definition.Needs, definition.NotAbove));
    }

    [Theory]
    [InlineData("AnalysisTimeoutMinutes", "0", "30", "30")]
    [InlineData("CpuLimitPercent", "100", "80", "80")]
    [InlineData("ConversionReserveBytes", "0", "1", "1073741824")]
    [InlineData("InteractiveQuietMilliseconds", "0", "2", "2000")]
    public void A_number_that_means_off_is_a_cleared_checkbox_and_ticking_it_proposes_a_value(string key, string off, string shown, string wire)
    {
        var edit = Edit(key, off);
        Assert.False(edit.On);
        Assert.False(edit.Changed);
        Assert.Equal(off, edit.Wire);

        edit.On = true;
        Assert.True(edit.Changed);
        Assert.Equal((shown, NumberProblem.None), (edit.Number!.Text, edit.Number.Problem));
        Assert.Equal(wire, edit.Wire);

        // off again is nothing changed, even after typing nonsense
        edit.Number.Text = "abc";
        edit.On = false;
        Assert.False(edit.Changed);
        Assert.Equal((off, NumberProblem.None), (edit.Wire, edit.Number.Problem));
    }

    [Theory]
    [InlineData("0", NumberProblem.MeansOff)]
    [InlineData("4", NumberProblem.OutOfRange)]
    [InlineData("5", NumberProblem.None)]
    [InlineData("1440", NumberProblem.None)]
    [InlineData("1441", NumberProblem.OutOfRange)]
    [InlineData("-1", NumberProblem.OutOfRange)]
    [InlineData("99999999999999999999999999", NumberProblem.OutOfRange)]
    [InlineData("7.5", NumberProblem.NotANumber)]
    [InlineData("", NumberProblem.NotANumber)]
    public void Only_numbers_in_the_range_are_fine(string text, NumberProblem problem)
    {
        var edit = Edit("AnalysisTimeoutMinutes", "30");
        edit.Number!.Text = text;
        Assert.Equal(problem, edit.Number.Problem);
    }

    [Fact]
    public void Sizes_are_edited_in_gigabytes_and_short_times_in_seconds()
    {
        var size = Edit("UploadMaxBytes", "2147483648");
        Assert.Equal(("2", 0.25m, 1024m), (size.Number!.Text, size.Number.Min, size.Number.Max));
        size.Number.Text = "1.5";
        Assert.Equal("1610612736", size.Wire);
        Assert.Equal(SettingUnit.Gigabytes, SettingEdit.UnitOf(size.Setting));

        var pause = Edit("IsbnLookup:RequestIntervalMilliseconds", "1100");
        Assert.Equal(("1.1", SettingUnit.Seconds), (pause.Number!.Text, SettingEdit.UnitOf(pause.Setting)));
        Assert.False(pause.Changed);
    }

    [Theory]
    [InlineData("en", "1", "Allowed is 5 to 1,440 minutes. A large book on a slow disk takes a few minutes")]
    [InlineData("en", "0", "Untick the box to switch this off. Otherwise allowed is 5 to 1,440 minutes. A large book")]
    [InlineData("en", "", "Enter a number: allowed is 5 to 1,440 minutes. A large book")]
    [InlineData("de", "1", "Erlaubt ist 5 bis ")]
    [InlineData("nl", "7.5", "Vul een heel getal in: toegestaan is 5 tot ")]
    public void The_message_says_what_is_allowed_and_why(string language, string text, string expected)
    {
        Show(language);
        var edit = Edit("AnalysisTimeoutMinutes", "30");
        edit.Number!.Text = text;
        Assert.StartsWith(expected, Text.NumberProblem(edit.Number, SettingUnit.Minutes, Text.SettingWhy("AnalysisTimeoutMinutes")));
    }

    [Fact]
    public void The_browser_gives_the_same_reasons_as_the_server_and_a_text_for_everything_that_is_off()
    {
        Show("en");
        foreach (var definition in ServerSettingDefinitions.All)
        {
            Assert.Equal(definition.Why, Text.SettingWhy(definition.Key));
            Assert.True((definition.Off is null) == (Text.SettingOff(definition.Key).Length == 0), definition.Key);
            if (definition.NotAbove is not null)
            {
                Assert.EndsWith(definition.NotAboveWhy + ".", Text.SettingNotAbove(definition.Key, "x", "1"));
            }
        }
    }

    [Fact]
    public void A_time_slot_is_switched_on_with_two_different_times()
    {
        var edit = Edit("IdentificationSlot", "");
        Assert.Equal((false, "", false), (edit.On, edit.Wire, edit.BadTimeRange));
        edit.On = true;
        Assert.Equal(("23:00-07:00", false), (edit.Wire, edit.BadTimeRange));
        foreach (var wrong in new[] { "23:00-", "-07:00", "-", "07:00-07:00" })
        {
            edit.Text = wrong;
            Assert.True(edit.BadTimeRange, wrong);
        }
    }

    [Theory]
    [InlineData("IsbnLookup:Sources", "dnb, KB", null)]
    [InlineData("IsbnLookup:Sources", "DNB, AMAZON", "AMAZON")]
    [InlineData("IsbnLookup:SourcesByGroup", "978-90: KB\n978-3 = none", null)]
    [InlineData("IsbnLookup:SourcesByGroup", "978-90: KB\nabc: KB", "abc: KB")]
    [InlineData("IsbnLookup:SourcesByGroup", "978-90 KB", "978-90 KB")]
    public void Unknown_catalogues_are_named(string key, string text, string? unknown)
    {
        var edit = Edit(key, "");
        edit.Text = text;
        Assert.Equal(unknown, edit.UnknownSource());
        // the server agrees
        Assert.Equal(unknown is null, ServerSettingDefinitions.Find(key)!.Normalize(text, out _) is not null);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("https://comics.example.org/", false)]
    [InlineData("comics.example.org", true)]
    [InlineData("https://comics.example.org/?a=1", true)]
    public void An_address_is_checked_before_it_is_sent(string text, bool bad)
    {
        var edit = Edit("PublicUrl", "");
        edit.Text = text;
        Assert.Equal(bad, edit.BadUrl);
    }

    [Fact]
    public void Yes_and_no_and_a_key_keep_their_meaning()
    {
        var flag = Edit("HeatGuard", "true");
        flag.On = false;
        Assert.Equal(("false", true), (flag.Wire, flag.Changed));
        var secret = Edit("IsbnLookup:GoogleBooksApiKey", "");
        Assert.False(secret.Changed);
        secret.Text = "key";
        Assert.True(secret.Changed);
    }
}
