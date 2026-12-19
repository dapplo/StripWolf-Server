namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/server/update</c> (admins): whether a newer version was released and whether this server can install
/// it itself (docs/stripwolf-api.md, "Updates"; docs/install.md, "Updating")
/// </summary>
/// <param name="CurrentVersion">The running version</param>
/// <param name="Installation">How the server was installed: <c>STANDALONE</c> (a download), <c>CONTAINER</c> (the Docker image) or <c>DEVELOPMENT</c></param>
/// <param name="Platform">The download that fits this machine (<c>linux-x64</c>, <c>win-x64</c>, ...), null when none is published for it</param>
/// <param name="Folder">The folder of the server's executable</param>
/// <param name="CanInstall">The server can install an update itself (<c>POST server/update/install</c>)</param>
/// <param name="Problem">Why it cannot: <c>CONTAINER</c>, <c>DEVELOPMENT</c>, <c>NOT_A_RELEASE</c>, <c>PLATFORM</c>, <c>READ_ONLY</c>; null when it can</param>
/// <param name="CheckEnabled">The server checks by itself every 12 hours (<c>StripWolf:Update:Check</c>)</param>
/// <param name="PreReleases">Pre-releases are offered (the setting <c>StripWolf:Update:PreReleases</c>, or this server runs one)</param>
/// <param name="LastCheck">When GitHub was last asked, null before the first check</param>
/// <param name="LastCheckError">Why that check failed, null when it worked</param>
/// <param name="Checking">A check runs now</param>
/// <param name="UpdateAvailable">At least one release is newer than the running version</param>
/// <param name="Latest">The newest release offered (also when it is the running one), null before a check or when none is published</param>
/// <param name="Newer">The releases newer than the running version, newest first, with their notes (at most 20)</param>
/// <param name="Install">An install in progress, or the last one that failed</param>
/// <param name="LastUpdate">The last update the server installed itself, null when there was none</param>
public sealed record UpdateStatusDto(
    string CurrentVersion,
    string Installation,
    string? Platform,
    string? Folder,
    bool CanInstall,
    string? Problem,
    bool CheckEnabled,
    bool PreReleases,
    DateTimeOffset? LastCheck,
    string? LastCheckError,
    bool Checking,
    bool UpdateAvailable,
    UpdateReleaseDto? Latest,
    IReadOnlyList<UpdateReleaseDto> Newer,
    UpdateInstallDto Install,
    UpdateOutcomeDto? LastUpdate);

/// <summary>A published release</summary>
/// <param name="Version">Its version, e.g. <c>0.2.0-ci.137</c></param>
/// <param name="Name">Its title</param>
/// <param name="PreRelease">A pre-release (every merge to main publishes one)</param>
/// <param name="Published">When it was published</param>
/// <param name="Notes">Its release notes (Markdown as written on GitHub)</param>
/// <param name="Url">Its page on GitHub</param>
public sealed record UpdateReleaseDto(string Version, string Name, bool PreRelease, DateTimeOffset? Published, string Notes, string Url);

/// <summary>An install of an update</summary>
/// <param name="Phase"><c>IDLE</c>, <c>DOWNLOADING</c>, <c>PREPARING</c> (unpacking and the new version's self-check), <c>RESTARTING</c> or <c>FAILED</c></param>
/// <param name="Version">The version being installed</param>
/// <param name="Bytes">Bytes downloaded so far</param>
/// <param name="TotalBytes">Size of the download</param>
/// <param name="Error">Why it failed (the running version was not changed)</param>
public sealed record UpdateInstallDto(string Phase, string? Version, long Bytes, long TotalBytes, string? Error);

/// <summary>The last update the server installed itself</summary>
/// <param name="FromVersion">The version before</param>
/// <param name="ToVersion">The version installed</param>
/// <param name="At">When</param>
/// <param name="Error">Why it failed (the old version was put back), null when it worked</param>
public sealed record UpdateOutcomeDto(string FromVersion, string ToVersion, DateTimeOffset At, string? Error);

/// <summary><c>POST /api/stripwolf/v1/admin/server/update/install</c>: the version to install (one of <see cref="UpdateStatusDto.Newer"/>)</summary>
public sealed record UpdateInstallRequestDto(string Version);
