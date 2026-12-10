namespace StripWolf.Server.Client.Logic;

/// <summary>A rough password strength hint (0-4): length and character variety. Only a hint; the server enforces nothing beyond length.</summary>
public static class PasswordStrength
{
    public const int MinLength = 8;

    public static int Score(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            return 0;
        }
        var classes = 0;
        if (password.Any(char.IsLower)) classes++;
        if (password.Any(char.IsUpper)) classes++;
        if (password.Any(char.IsDigit)) classes++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) classes++;
        var score = 1;
        if (password.Length >= 12) score++;
        if (password.Length >= 16) score++;
        if (classes >= 3) score++;
        if (password.Distinct().Count() < 5) score = 1;
        return Math.Min(score, 4);
    }

    public static bool LooksLikeEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 254 && email.IndexOf('@') is > 0 and var at && at < email.Length - 1 && !email.Contains(' ');
}
