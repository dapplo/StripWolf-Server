namespace StripWolf.Server.Client.Logic;

/// <summary>What a page of <see cref="KeyPages"/> is for; <c>Text.KeyPage</c> names it</summary>
public enum KeyPage
{
    GoogleBooksApi,
    GoogleCredentials,
    MetronSignUp,
    MetronTokens,
    GcdRegister,
    RemoteApiKeys,
}

/// <summary>A link to a page where a key is made or prepared</summary>
public sealed record KeyPageLink(KeyPage Page, string Url);

/// <summary>The pages of other services where the user makes the key or token this server asks for</summary>
public static class KeyPages
{
    /// <summary>The pages for a secret setting, in the order the user needs them; empty for a setting without one</summary>
    public static IReadOnlyList<KeyPageLink> ForSetting(string key) => key switch
    {
        // Google refuses a key while the Books API is off in its project, so that page comes first
        "IsbnLookup:GoogleBooksApiKey" =>
        [
            new(KeyPage.GoogleBooksApi, "https://console.cloud.google.com/apis/library/books.googleapis.com"),
            new(KeyPage.GoogleCredentials, "https://console.cloud.google.com/apis/credentials"),
        ],
        "IsbnLookup:MetronApiToken" =>
        [
            new(KeyPage.MetronSignUp, "https://metron.cloud/accounts/signup/"),
            new(KeyPage.MetronTokens, "https://metron.cloud/accounts/tokens/"),
        ],
        // no key: the account's own user name and password
        "IsbnLookup:GcdPassword" => [new(KeyPage.GcdRegister, "https://www.comics.org/accounts/register/")],
        _ => [],
    };

    /// <summary>The page of a Komga or StripWolf Server where its user makes an API key; empty until the address is a complete http(s) one</summary>
    public static IReadOnlyList<KeyPageLink> ForRemote(string kind, string? address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return [];
        }
        // a server behind a proxy can live below a path, which stays; a query or fragment does not belong to it
        var server = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
        return [new(KeyPage.RemoteApiKeys, server + (kind == RemoteKinds.Komga ? "/account/api-keys" : "/account"))];
    }
}
