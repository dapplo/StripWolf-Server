using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Server;

/// <summary>The temperature guard in the running server: the Server page's numbers and the notices where background work is shown</summary>
public class HeatGuardServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class HotSensors : ITemperatureSensors
    {
        public IReadOnlyList<TemperatureSensor> Read() =>
        [
            new("hwmon:coretemp/temp1", "coretemp", "Package id 0", 88.5, 105, 105, true),
            new("hwmon:drivetemp/temp1", "drivetemp", null, 44, null, null, false),
        ];

        public double? ShutdownCelsius() => 95;
    }

    [Fact]
    public async Task A_hot_server_shows_why_its_background_work_is_paused()
    {
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ITemperatureSensors>(new HotSensors()) };
        server.Settings["StripWolf:HeatGuard"] = "true";
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        var status = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct));
        var temperature = status["temperature"]!;
        Assert.Equal("PAUSED", temperature["state"]!["level"]!.GetValue<string>());
        Assert.Equal(88.5, temperature["state"]!["celsius"]!.GetValue<double>());
        Assert.Equal("coretemp Package id 0", temperature["state"]!["sensor"]!.GetValue<string>());
        Assert.Equal(75, temperature["state"]!["slowAt"]!.GetValue<int>());
        Assert.Equal(85, temperature["state"]!["pauseAt"]!.GetValue<int>());
        Assert.Equal(30, temperature["state"]!["stepBackSeconds"]!.GetValue<int>());
        Assert.Null(temperature["state"]!["stepsBackInSeconds"]);
        Assert.Equal("SYNOLOGY", temperature["limitSource"]!.GetValue<string>());
        Assert.Equal("hwmon:coretemp/temp1", temperature["sensorId"]!.GetValue<string>());
        Assert.Equal(2, temperature["sensors"]!.AsArray().Count);

        var progress = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
        Assert.Equal("PAUSED", progress["heat"]!["level"]!.GetValue<string>());
        // not an admin's pause: nothing to resume
        Assert.Null(progress["backgroundPausedSince"]);
        var conversions = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct));
        Assert.Equal("PAUSED", conversions["heat"]!["level"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_tests_own_servers_do_not_guard()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var status = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct));
        Assert.Equal("OFF", status["temperature"]!["state"]!["level"]!.GetValue<string>());
    }
}
