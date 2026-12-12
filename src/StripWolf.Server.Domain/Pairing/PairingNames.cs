namespace StripWolf.Server.Domain;

/// <summary>Names a pairing stores</summary>
public static class PairingNames
{
    /// <summary>
    /// A device name fit for an API key comment: control and format characters removed, white space collapsed, at most 40
    /// characters (never splitting a surrogate pair); null when nothing is left
    /// </summary>
    public static string? DeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var builder = new System.Text.StringBuilder(Math.Min(name.Length, 64));
        var space = false;
        foreach (var c in name)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(c);
            if (builder.Length >= 40)
            {
                break;
            }
        }
        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }
        return builder.Length > 0 ? builder.ToString() : null;
    }
}
