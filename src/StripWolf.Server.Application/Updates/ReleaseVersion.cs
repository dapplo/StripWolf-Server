using System.Globalization;

namespace StripWolf.Server.Application.Updates;

/// <summary>
/// A release version as <c>build/version.sh</c> writes it, ordered by Semantic Versioning 2.0: <c>1.2.0</c> (a release),
/// <c>1.2.0-beta.1</c> (a hand-made pre-release) and <c>0.2.0-ci.137</c> (the pre-release of a merge to main; the commit count rises
/// with every merge, so they sort in merge order and below the release they lead to). Build metadata (<c>+...</c>) is ignored.
/// A branch name or <c>dev</c> is no release version (<see cref="TryParse"/> fails).
/// </summary>
public sealed class ReleaseVersion : IComparable<ReleaseVersion>, IEquatable<ReleaseVersion>
{
    private readonly string[] _preRelease;

    private ReleaseVersion(int major, int minor, int patch, string[] preRelease, string text)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        _preRelease = preRelease;
        Text = text;
    }

    public int Major { get; }

    public int Minor { get; }

    public int Patch { get; }

    /// <summary>A pre-release (<c>-ci.137</c>, <c>-beta.1</c>)</summary>
    public bool IsPreRelease => _preRelease.Length > 0;

    /// <summary>The version as written, without a leading <c>v</c> and without build metadata</summary>
    public string Text { get; }

    /// <summary>Reads <c>1.2.0</c>, <c>v1.2.0</c>, <c>1.2.0-ci.137</c>; false for anything else (a branch name, <c>dev</c>)</summary>
    public static bool TryParse(string? value, out ReleaseVersion version)
    {
        version = null!;
        var text = (value ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }
        if (text.IndexOf('+') is var plus and >= 0)
        {
            text = text[..plus];
        }
        if (text.Length is 0 or > 100)
        {
            return false;
        }
        var dash = text.IndexOf('-');
        var core = dash < 0 ? text : text[..dash];
        var parts = core.Split('.');
        if (parts.Length != 3 || !Number(parts[0], out var major) || !Number(parts[1], out var minor) || !Number(parts[2], out var patch))
        {
            return false;
        }
        string[] preRelease = [];
        if (dash >= 0)
        {
            preRelease = text[(dash + 1)..].Split('.');
            if (preRelease.Any(identifier => identifier.Length == 0 || !identifier.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
            {
                return false;
            }
        }
        version = new ReleaseVersion(major, minor, patch, preRelease, text);
        return true;
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0)
        {
            return core;
        }
        // a pre-release sorts below its release
        if (_preRelease.Length == 0 || other._preRelease.Length == 0)
        {
            return (_preRelease.Length == 0, other._preRelease.Length == 0) switch
            {
                (true, true) => 0,
                (true, false) => 1,
                _ => -1,
            };
        }
        for (var i = 0; i < Math.Min(_preRelease.Length, other._preRelease.Length); i++)
        {
            var compared = CompareIdentifiers(_preRelease[i], other._preRelease[i]);
            if (compared != 0)
            {
                return compared;
            }
        }
        return _preRelease.Length.CompareTo(other._preRelease.Length);
    }

    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ReleaseVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', _preRelease));

    public override string ToString() => Text;

    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;

    // numeric identifiers compare as numbers and sort below alphanumeric ones (SemVer 2.0, rule 11)
    private static int CompareIdentifiers(string left, string right)
    {
        var leftNumber = Number(left, out var a);
        var rightNumber = Number(right, out var b);
        return (leftNumber, rightNumber) switch
        {
            (true, true) => a.CompareTo(b),
            (true, false) => -1,
            (false, true) => 1,
            _ => string.CompareOrdinal(left, right) switch { < 0 => -1, > 0 => 1, _ => 0 },
        };
    }

    private static bool Number(string text, out int value)
    {
        value = 0;
        return text.Length is > 0 and <= 9 && text.All(char.IsAsciiDigit)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
