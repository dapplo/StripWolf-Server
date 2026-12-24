using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Catalogues;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Server;

/// <summary>Server settings admins change in the browser on top of the container's (<c>GET/PUT /api/stripwolf/v1/admin/settings</c>)</summary>
public sealed class ServerSettingsTests
{
    private static int IdentificationWorkersFor(string speed) =>
        SearchSpeeds.Books(speed, Environment.ProcessorCount);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemorySettings : IServerSettingRepository
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(Values.GetValueOrDefault(name));

        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default)
        {
            if (value is null)
            {
                Values.Remove(name);
            }
            else
            {
                Values[name] = value;
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_live_value_wins_over_the_container_at_once_and_a_reset_brings_the_container_back()
    {
        var options = new StripWolfOptions { SessionHours = 6 };
        var store = new MemorySettings();
        var settings = new ServerSettings(options, store, NullLogger<ServerSettings>.Instance);

        var before = (await settings.ListAsync(Ct)).Single(state => state.Definition.Key == "SessionHours");
        Assert.Equal(ServerSettingSource.Container, before.Source);
        Assert.Equal("6", before.Value);
        Assert.Equal(ServerSettingSource.Default, (await settings.ListAsync(Ct)).Single(state => state.Definition.Key == "RememberMeDays").Source);

        var after = (await settings.UpdateAsync(new Dictionary<string, string?> { ["sessionhours"] = " 2 " }, [], Ct)).Single(state => state.Definition.Key == "SessionHours");
        Assert.Equal(2, options.SessionHours);
        Assert.Equal(ServerSettingSource.Override, after.Source);
        Assert.Equal("6", after.ContainerValue);
        Assert.False(after.RestartNeeded);
        Assert.Equal("2", store.Values["option:SessionHours"]);

        await settings.UpdateAsync(new Dictionary<string, string?>(), ["SessionHours"], Ct);
        Assert.Equal(6, options.SessionHours);
        Assert.Empty(store.Values);
    }

    [Fact]
    public async Task A_restart_value_waits_for_the_next_start()
    {
        var store = new MemorySettings();
        var options = new StripWolfOptions();
        var settings = new ServerSettings(options, store, NullLogger<ServerSettings>.Instance);
        var state = (await settings.UpdateAsync(new Dictionary<string, string?> { ["ScanWorkers"] = "3" }, [], Ct)).Single(s => s.Definition.Key == "ScanWorkers");
        Assert.Equal(0, options.ScanWorkers);
        Assert.True(state.RestartNeeded);
        Assert.Equal("0", state.RunningValue);
        Assert.Equal("3", state.Value);
        Assert.True(await settings.RestartNeededAsync(Ct));

        // the next start
        var restarted = new StripWolfOptions();
        var next = new ServerSettings(restarted, store, NullLogger<ServerSettings>.Instance);
        await next.LoadAsync(Ct);
        Assert.Equal(3, restarted.ScanWorkers);
        Assert.False(await next.RestartNeededAsync(Ct));
    }

    [Fact]
    public async Task An_invalid_value_changes_nothing()
    {
        var store = new MemorySettings();
        var options = new StripWolfOptions();
        var settings = new ServerSettings(options, store, NullLogger<ServerSettings>.Instance);
        foreach (var (key, value) in new[] { ("SessionHours", "0"), ("ImageWorkers", "many"), ("PublicUrl", "ftp://x"), ("IsbnLookup:Sources", "DNB, AMAZON"),
            ("IsbnLookup:SourcesByGroup", "abc: KB"), ("ConvertOnScan", "yes"), ("DataPath", "/tmp"), ("ServerName", "a\nb"),
            ("IdentificationSpeed", "TURBO"), ("IdentificationSlot", "23:00-"), ("IdentificationSlot", "23:00-23:00"), ("IdentificationSlotSpeed", "") })
        {
            var error = await Assert.ThrowsAsync<ServiceException>(() => settings.UpdateAsync(new Dictionary<string, string?> { ["RememberMeDays"] = "7", [key] = value }, [], Ct));
            Assert.Equal(ServiceError.BadRequest, error.Error);
        }
        Assert.Empty(store.Values);
        Assert.Equal(30, options.RememberMeDays);
    }

    [Fact]
    public async Task A_stored_number_outside_the_limits_becomes_the_nearest_allowed_one_and_anything_else_is_left_out()
    {
        var store = new MemorySettings();
        store.Values["option:SessionHours"] = "999999";
        store.Values["option:PdfJpegQuality"] = "1";
        store.Values["option:IdleTrimSeconds"] = "0";
        store.Values["option:PairingMinutes"] = "soon";
        var options = new StripWolfOptions();
        await new ServerSettings(options, store, NullLogger<ServerSettings>.Instance).LoadAsync(Ct);
        Assert.Equal(24 * 30, options.SessionHours);
        Assert.Equal(40, options.PdfJpegQuality);
        // off stays off
        Assert.Equal(0, options.IdleTrimSeconds);
        Assert.Equal(5, options.PairingMinutes);
    }

    [Fact]
    public void Every_number_has_a_range_that_holds_its_default_and_says_why()
    {
        var defaults = new StripWolfOptions();
        foreach (var definition in ServerSettingDefinitions.All)
        {
            if (definition.Kind is ServerSettingKind.Integer or ServerSettingKind.Bytes)
            {
                Assert.True(definition.Min < definition.Max && definition.Why.EndsWith('.'), definition.Key);
                // 0 never hides in a range: a number that means "off" is the setting's Off
                Assert.True(definition.Min > 0, definition.Key);
            }
            Assert.True(definition.Normalize(definition.Read(defaults), out var error) is not null, error);
            Assert.True((definition.Off is null) == (definition.Proposal is null), definition.Key);
            if (definition.Off is { } off)
            {
                Assert.Equal(off, definition.Normalize(off, out _));
                Assert.NotEqual(off, definition.Proposal);
                Assert.Equal(definition.Proposal, definition.Normalize(definition.Proposal, out _));
            }
            foreach (var other in new[] { definition.Needs, definition.NotAbove })
            {
                Assert.True(other is null || ServerSettingDefinitions.Find(other) is not null, definition.Key);
            }
        }
    }

    [Theory]
    [InlineData("CpuLimitPercent", "5", "CpuLimitPercent must be from 10 to 99, or 100 to switch it off. Below 10 % background work would hardly get anywhere, and 100 % is no limit.")]
    [InlineData("CpuLimitPercent", "0", "CpuLimitPercent must be from 10 to 99, or 100 to switch it off. Below 10 %")]
    [InlineData("AnalysisTimeoutMinutes", "1", "AnalysisTimeoutMinutes must be from 5 to 1440, or 0 to switch it off. A large book")]
    [InlineData("SessionHours", "0", "SessionHours must be from 1 to 720. Less than an hour")]
    [InlineData("SessionHours", "1.5", "SessionHours must be a whole number from 1 to 720. Less than an hour")]
    public void An_error_says_what_is_allowed_and_why(string key, string value, string expected)
    {
        Assert.Null(ServerSettingDefinitions.Find(key)!.Normalize(value, out var error));
        Assert.StartsWith(expected, error);
    }

    [Fact]
    public async Task Settings_that_belong_together_must_fit()
    {
        var options = new StripWolfOptions();
        var settings = new ServerSettings(options, new MemorySettings(), NullLogger<ServerSettings>.Instance);
        // only one of them is set: the other is automatic, so there is nothing to compare
        await settings.UpdateAsync(new Dictionary<string, string?> { ["HeatSlowCelsius"] = "80" }, [], Ct);
        var error = await Assert.ThrowsAsync<ServiceException>(() => settings.UpdateAsync(new Dictionary<string, string?> { ["HeatPauseCelsius"] = "70" }, [], Ct));
        Assert.Equal("HeatSlowCelsius (80) must not be higher than HeatPauseCelsius (70): background work would pause before it ever slowed down", error.Message);
        Assert.Equal(0, options.HeatPauseCelsius);
        // both at once, and a reset on one side
        await settings.UpdateAsync(new Dictionary<string, string?> { ["HeatSlowCelsius"] = "60", ["HeatPauseCelsius"] = "70" }, [], Ct);
        await settings.UpdateAsync(new Dictionary<string, string?> { ["HeatSlowCelsius"] = "90" }, ["HeatPauseCelsius"], Ct);
        Assert.Equal((90, 0), (options.HeatSlowCelsius, options.HeatPauseCelsius));
        await Assert.ThrowsAsync<ServiceException>(() => settings.UpdateAsync(new Dictionary<string, string?> { ["UploadSessionsTotal"] = "2" }, [], Ct));
    }

    [Theory]
    [InlineData("IsbnLookup:Sources", " dnb ,kb, DNB ", "DNB, KB")]
    [InlineData("IsbnLookup:Sources", "", "")]
    [InlineData("IsbnLookup:SourcesByGroup", "978-90: kb , openlibrary\n978-3=NONE", "9783: NONE\n97890: KB, OPENLIBRARY")]
    [InlineData("PublicUrl", " https://comics.example.org/ ", "https://comics.example.org")]
    [InlineData("IdentificationSlot", " 23:00 - 07:00 ", "23:00-07:00")]
    [InlineData("IdentificationSlot", "", "")]
    [InlineData("IdentificationSlotSpeed", "quiet", "QUIET")]
    [InlineData("PublicUrl", "", "")]
    [InlineData("ConvertOnScan", "TRUE", "true")]
    [InlineData("UploadMaxBytes", "268435456", "268435456")]
    [InlineData("CpuLimitPercent", "100", "100")]
    [InlineData("HeatSlowCelsius", "0", "0")]
    public void Values_are_normalized(string key, string value, string expected)
    {
        var definition = ServerSettingDefinitions.Find(key)!;
        Assert.Equal(expected, definition.Normalize(value, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void Every_key_is_unique_and_round_trips_through_the_options()
    {
        Assert.Equal(ServerSettingDefinitions.All.Count, ServerSettingDefinitions.All.Select(d => d.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var defaults = new StripWolfOptions();
        foreach (var definition in ServerSettingDefinitions.All)
        {
            var value = definition.Read(defaults);
            var options = new StripWolfOptions();
            definition.Write(options, definition.Normalize(value, out _) ?? value);
            Assert.Equal(value, definition.Read(options));
        }
    }

    private static async Task<JsonObject> SettingAsync(HttpClient client, string key)
    {
        var all = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/settings", Ct));
        return all["settings"]!.AsArray().Single(setting => setting!["key"]!.GetValue<string>() == key)!.AsObject();
    }

    [Fact]
    public async Task Admins_change_settings_in_the_browser_and_they_survive_a_restart()
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:GoogleBooksApiKey"] = "container-key";
        try
        {
            var key = await UploadServer.ClaimAndKeyAsync(server);
            using (var admin = server.WithApiKey(key))
            {
                using (var anonymous = server.Anonymous())
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stripwolf/v1/admin/settings", Ct)).StatusCode);
                }
                using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "reader@example.com", password = "reader-password-1", roles = new[] { "PAGE_STREAMING" } }, Ct))
                {
                    created.EnsureSuccessStatusCode();
                }
                using (var reader = server.WithBasic("reader@example.com", "reader-password-1"))
                {
                    Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/settings", Ct)).StatusCode);
                    Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new { SessionHours = "1" } }, Ct)).StatusCode);
                }

                // the test server's container sets ImageWorkers=1
                var workers = await SettingAsync(admin, "ImageWorkers");
                Assert.Equal("container", workers["source"]!.GetValue<string>());
                Assert.Equal("restart", workers["apply"]!.GetValue<string>());
                // a setting with fixed values names them, takes any case and counts at once
                var speed = await SettingAsync(admin, "IdentificationSpeed");
                Assert.Equal(("choice", "QUIET", "live", "default"), (speed["kind"]!.GetValue<string>(), speed["value"]!.GetValue<string>(),
                    speed["apply"]!.GetValue<string>(), speed["source"]!.GetValue<string>()));
                Assert.Equal(["QUIET", "BALANCED", "FAST"], speed["choices"]!.AsArray().Select(choice => choice!.GetValue<string>()));
                Assert.Null(workers["choices"]);
                Assert.Null(workers["off"]);
                // a number that means "off" is told apart from the range, with what to propose and what must fit
                var slow = await SettingAsync(admin, "HeatSlowCelsius");
                Assert.Equal(("0", "75", "HeatGuard", "HeatPauseCelsius"), (slow["off"]!.GetValue<string>(), slow["suggested"]!.GetValue<string>(),
                    slow["needs"]!.GetValue<string>(), slow["notAbove"]!.GetValue<string>()));
                (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string> { ["IdentificationSpeed"] = "balanced" } }, Ct)).EnsureSuccessStatusCode();
                Assert.Equal("BALANCED", (await SettingAsync(admin, "IdentificationSpeed"))["value"]!.GetValue<string>());
                (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string> { ["IdentificationSpeed"] = "quiet" } }, Ct)).EnsureSuccessStatusCode();
                Assert.Equal("QUIET", (await SettingAsync(admin, "IdentificationSpeed"))["value"]!.GetValue<string>());
                Assert.Equal(1, server.Services.GetRequiredService<StripWolf.Server.Application.Identification.IdentificationWorkers>().Books);
                (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string>(), reset = new[] { "IdentificationSpeed" } }, Ct)).EnsureSuccessStatusCode();
                // a time slot around the server's time of day gives its speed at once; the list tells the clock it follows
                var identification = server.Services.GetRequiredService<StripWolf.Server.Application.Identification.IdentificationWorkers>();
                var now = DateTime.Now;
                var slot = $"{now.AddHours(-1):HH':'mm}-{now.AddHours(1):HH':'mm}";
                Assert.Equal(("timeRange", ""), ((await SettingAsync(admin, "IdentificationSlot"))["kind"]!.GetValue<string>(), (await SettingAsync(admin, "IdentificationSlot"))["value"]!.GetValue<string>()));
                Assert.Equal("FAST", (await SettingAsync(admin, "IdentificationSlotSpeed"))["value"]!.GetValue<string>());
                using (var slotted = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings",
                    new { values = new Dictionary<string, string> { ["IdentificationSlot"] = slot, ["IdentificationSlotSpeed"] = "BALANCED" } }, Ct))
                {
                    var list = await TestServer.JsonAsync(slotted);
                    Assert.Matches("^[0-2][0-9]:[0-5][0-9]$", list["serverTime"]!.GetValue<string>());
                    Assert.Matches("^[+-][01][0-9]:[0-5][0-9]$", list["serverTimeZone"]!.GetValue<string>());
                }
                Assert.Equal(slot, (await SettingAsync(admin, "IdentificationSlot"))["value"]!.GetValue<string>());
                Assert.Equal(("BALANCED", IdentificationWorkersFor("BALANCED")), (identification.Speed, identification.Books));
                (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string> { ["IdentificationSlot"] = "" } }, Ct)).EnsureSuccessStatusCode();
                Assert.Equal("QUIET", identification.Speed);
                (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string>(), reset = new[] { "IdentificationSlot", "IdentificationSlotSpeed" } }, Ct)).EnsureSuccessStatusCode();
                var secret = await SettingAsync(admin, "IsbnLookup:GoogleBooksApiKey");
                Assert.Equal("", secret["value"]!.GetValue<string>());
                Assert.True(secret["valueSet"]!.GetValue<bool>());

                using (var bad = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { values = new Dictionary<string, string> { ["SessionHours"] = "2", ["ScanWorkers"] = "99" } }, Ct))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                }

                using var saved = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new
                {
                    values = new Dictionary<string, string>
                    {
                        ["SessionHours"] = "2",
                        ["ScanWorkers"] = "3",
                        ["IsbnLookup:GoogleBooksApiKey"] = "browser-key",
                        ["IsbnLookup:SourcesByGroup"] = "978-90: OPENLIBRARY",
                    },
                }, Ct);
                var body = await saved.Content.ReadAsStringAsync(Ct);
                Assert.True(saved.IsSuccessStatusCode, body);
                Assert.DoesNotContain("browser-key", body, StringComparison.Ordinal);
                Assert.DoesNotContain("container-key", body, StringComparison.Ordinal);
                Assert.True(JsonNode.Parse(body)!["restartNeeded"]!.GetValue<bool>());

                var options = server.Services.GetRequiredService<StripWolfOptions>();
                Assert.Equal(2, options.SessionHours);
                Assert.Equal(0, options.ScanWorkers);
                Assert.Equal("browser-key", options.IsbnLookup.GoogleBooksApiKey);
                // the catalogue client takes the new list at once
                var catalogues = (CatalogueClient)server.Services.GetRequiredService<IBookCatalogues>();
                Assert.Equal([StripWolf.Formats.Catalogues.LookupSources.OpenLibrary], catalogues.SourcesFor("9789012345678"));
            }

            server = await server.RestartAsync();
            using (var admin = server.WithApiKey(key))
            {
                var options = server.Services.GetRequiredService<StripWolfOptions>();
                Assert.Equal(2, options.SessionHours);
                Assert.Equal(3, options.ScanWorkers);
                Assert.Equal("browser-key", options.IsbnLookup.GoogleBooksApiKey);
                var all = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/settings", Ct));
                Assert.False(all["restartNeeded"]!.GetValue<bool>());
                Assert.Equal("override", (await SettingAsync(admin, "ScanWorkers"))["source"]!.GetValue<string>());

                using var reset = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new { reset = new[] { "SessionHours", "IsbnLookup:GoogleBooksApiKey" } }, Ct);
                reset.EnsureSuccessStatusCode();
                Assert.Equal(12, options.SessionHours);
                Assert.Equal("container-key", options.IsbnLookup.GoogleBooksApiKey);
                Assert.Equal("container", (await SettingAsync(admin, "IsbnLookup:GoogleBooksApiKey"))["source"]!.GetValue<string>());
            }
        }
        finally
        {
            await server.DisposeAsync();
        }
    }
}
