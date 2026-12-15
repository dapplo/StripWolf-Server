using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>
/// The way back in when the admin password is lost (docs/api-auth.md, "A lost admin password"): with
/// <c>StripWolf:ResetAdminPassword</c> set, a start makes a one-time code, writes it to the log and to
/// <see cref="CodeFileName"/> in the data folder (with the admin accounts), and <see cref="ResetAsync"/> sets a new password for an
/// admin to whoever has that code. Reading the code takes access to the server itself (its log or its data folder), which is what
/// owns the server anyway; nobody who only reaches the web page can use it. The code works once; a restart with the setting still
/// on makes a new one, so the setting is to be removed afterwards. Without the setting nothing here is reachable.
/// </summary>
public sealed class AdminPasswordReset(
    StripWolfOptions options,
    ServerPaths paths,
    IUserRepository users,
    UserAdministration administration,
    TimeProvider clock,
    ILogger<AdminPasswordReset> logger)
{
    /// <summary>The file in the data folder that holds the code while a reset is possible</summary>
    public const string CodeFileName = "password-reset-code.txt";

    /// <summary>Wrong codes accepted within <see cref="FailureWindow"/> (from any address) before every attempt is refused for a while</summary>
    public const int MaxFailures = 20;

    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);

    public const string WrongCode = "The reset code is wrong";
    public const string AccountNeeded = "Several admins exist: name the email address of the one to reset (they are listed next to the code)";

    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";
    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly SemaphoreSlim _busy = new(1, 1);
    private string? _code;

    /// <summary>True while a code of this start can still be used</summary>
    public bool Available => Volatile.Read(ref _code) is not null;

    private string CodeFile => Path.Combine(paths.DataPath, CodeFileName);

    /// <summary>At start: makes the code when the setting asks for it, and removes the file of an earlier start otherwise</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.ResetAdminPassword)
        {
            DeleteCodeFile();
            return;
        }
        var admins = await AdminsAsync(cancellationToken);
        if (admins.Count == 0)
        {
            DeleteCodeFile();
            logger.LogWarning("StripWolf__ResetAdminPassword is set, but there is no admin account: open the server in a browser to claim it, and remove the setting");
            return;
        }
        var code = NewCode();
        var text = new StringBuilder()
            .AppendLine(code)
            .AppendLine()
            .AppendLine("Open the server in a browser, choose \"Lost your password?\" on the sign-in page and enter this code.")
            .AppendLine("It works once. Remove StripWolf__ResetAdminPassword afterwards.")
            .AppendLine()
            .AppendLine("Admin accounts:");
        foreach (var admin in admins)
        {
            text.Append("  ").AppendLine(admin.Email);
        }
        await File.WriteAllTextAsync(CodeFile, text.ToString(), cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(CodeFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Volatile.Write(ref _code, code);
        logger.LogWarning("An admin password can be reset (StripWolf__ResetAdminPassword): open the server in a browser, choose \"Lost your password?\" and enter the code {Code}. Remove the setting afterwards.", code);
    }

    /// <summary>
    /// Sets <paramref name="password"/> for an admin: the one with <paramref name="email"/>, or the only one when no email is given.
    /// Every session of that admin ends. Returns the user. Throws 404 when no reset is possible, 429 after too many wrong codes,
    /// 403 for a wrong code, 400 when the account is unclear or the password too short.
    /// </summary>
    public async Task<User> ResetAsync(string? code, string? email, string? password, CancellationToken cancellationToken)
    {
        await _busy.WaitAsync(cancellationToken);
        try
        {
            var expected = _code ?? throw ServiceException.NotFound();
            var now = clock.GetUtcNow();
            while (_failures.Count > 0 && now - _failures.Peek() >= FailureWindow)
            {
                _failures.Dequeue();
            }
            if (_failures.Count >= MaxFailures)
            {
                var wait = _failures.Peek() + FailureWindow - now;
                throw new ServiceException(ServiceError.TooManyRequests, "Too many attempts, try again later")
                {
                    Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["Retry-After"] = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    },
                };
            }
            if (!SameCode(code, expected))
            {
                _failures.Enqueue(now);
                throw new ServiceException(ServiceError.Forbidden, WrongCode);
            }
            administration.ValidatePassword(password);
            var admins = await AdminsAsync(cancellationToken);
            var wanted = email?.Trim() ?? "";
            var admin = wanted.Length > 0
                ? admins.FirstOrDefault(user => string.Equals(user.Email, wanted, StringComparison.OrdinalIgnoreCase))
                : admins.Count == 1 ? admins[0] : null;
            if (admin is null)
            {
                throw ServiceException.BadRequest(wanted.Length > 0 ? "No admin has this email address (the admins are listed next to the code)" : AccountNeeded);
            }
            if (!await administration.ChangePasswordAsync(admin.Id, password, cancellationToken))
            {
                throw ServiceException.NotFound();
            }
            // used: this start accepts no further reset
            Volatile.Write(ref _code, null);
            DeleteCodeFile();
            logger.LogWarning("The password of the admin {Email} was reset with the reset code. Remove StripWolf__ResetAdminPassword now: with it, every start makes a new code.", admin.Email);
            return admin;
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task<List<User>> AdminsAsync(CancellationToken cancellationToken) =>
        [.. (await users.ListAsync(cancellationToken)).Where(user => user.Roles.Contains(UserRoles.Admin)).OrderBy(user => user.Email, StringComparer.OrdinalIgnoreCase)];

    private void DeleteCodeFile()
    {
        try
        {
            File.Delete(CodeFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("{File} could not be removed ({Reason}); the code in it no longer works", CodeFile, exception.Message);
        }
    }

    private static string NewCode()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 12; i++)
        {
            if (i is 4 or 8)
            {
                builder.Append('-');
            }
            builder.Append(CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]);
        }
        return builder.ToString();
    }

    private static bool SameCode(string? given, string expected)
    {
        static byte[] Digest(string text) =>
            SHA256.HashData(Encoding.UTF8.GetBytes(new string([.. text.Where(c => c is not ('-' or ' ')).Select(char.ToUpperInvariant)])));
        return given is { Length: > 0 and <= 64 } && CryptographicOperations.FixedTimeEquals(Digest(given), Digest(expected));
    }
}
