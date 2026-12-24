using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Client;

/// <summary>The book page names the catalogue an ISBN lookup could not ask, and why, instead of "a catalogue could not be reached"</summary>
public class IsbnLookupTextTests
{
    private static readonly DateTime LookedUp = new(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_partial_lookup_names_the_catalogue_and_why()
    {
        var lookup = new BookIsbnLookupDto("9789088105449", "PARTIAL", LookedUp, [])
        {
            Unavailable = [new IsbnUnavailableCatalogueDto("GOOGLEBOOKS", "RATE_LIMITED", "daily quota used up", null)],
        };
        Assert.Equal("Nothing filled in (the details were already there) (2026-12-14) · Google Books used up its daily quota (an API key raises it, see docs/isbn-lookup.md); asked again later",
            Text.IsbnLookupOrigin(lookup));

        var failed = new BookIsbnLookupDto("9789088105449", "FAILED", LookedUp, [])
        {
            Unavailable = [new IsbnUnavailableCatalogueDto("KB", "FAILED", "no answer in time", null), new IsbnUnavailableCatalogueDto("OPENLIBRARY", "RATE_LIMITED", null, null)],
        };
        Assert.Equal("KB (Netherlands) could not be reached (no answer in time); tried again later · Open Library asked to wait; asked again later",
            Text.IsbnLookupOrigin(failed));

        // older answers without the list keep the general text
        Assert.EndsWith("a catalogue could not be reached; tried again later (2026-12-14)", Text.IsbnLookupOrigin(new BookIsbnLookupDto("1", "PARTIAL", LookedUp, [])));
    }

    [Fact]
    public void A_refused_key_or_account_says_where_to_fix_it()
    {
        // the server's reasons (CatalogueClient.GoogleKeyRefused, MetronSignInRefused), which the client cannot reference
        Assert.Equal(StripWolf.Catalogues.CatalogueClient.GoogleKeyRefused, "API key refused: check the Google Books API key");
        Assert.Equal(StripWolf.Catalogues.CatalogueClient.MetronSignInRefused, "sign-in refused: check the Metron API token");
        Assert.Equal(StripWolf.Catalogues.CatalogueClient.GcdSignInRefused, "sign-in refused: check the comics.org account");
        Assert.Equal(StripWolf.Catalogues.CatalogueClient.GcdNeedsAccount, "hourly limit without an account used up");
        Assert.StartsWith("Grand Comics Database refused the sign-in (check the comics.org user name and password under Settings)",
            Text.IsbnUnavailable([new IsbnUnavailableCatalogueDto("GCD", "RATE_LIMITED", StripWolf.Catalogues.CatalogueClient.GcdSignInRefused, null)]));
        Assert.StartsWith("Grand Comics Database allows only a few requests an hour without an account",
            Text.IsbnUnavailable([new IsbnUnavailableCatalogueDto("GCD", "RATE_LIMITED", StripWolf.Catalogues.CatalogueClient.GcdNeedsAccount, null)]));
        Assert.Equal("Google Books refused the API key (check it under Settings, ISBN lookup); asked again later",
            Text.IsbnUnavailable([new IsbnUnavailableCatalogueDto("GOOGLEBOOKS", "RATE_LIMITED", "API key refused: check the Google Books API key", null)]));
        Assert.Equal("Metron refused the sign-in (check the Metron API token under Settings); asked again later",
            Text.IsbnUnavailable([new IsbnUnavailableCatalogueDto("METRON", "RATE_LIMITED", "sign-in refused: check the Metron API token", null)]));
    }

    [Fact]
    public void The_toast_names_the_catalogue_too()
    {
        IsbnUnavailableCatalogueDto[] google = [new("GOOGLEBOOKS", "RATE_LIMITED", "daily quota used up", null)];
        Assert.Equal("Found, but every detail it knows is already filled in. Google Books used up its daily quota (an API key raises it, see docs/isbn-lookup.md); asked again later",
            Text.IsbnLookupResult("PARTIAL", [], google));
        Assert.Equal("Filled in: title. Google Books used up its daily quota (an API key raises it, see docs/isbn-lookup.md); asked again later",
            Text.IsbnLookupResult("PARTIAL", ["title"], google));
        Assert.Equal("Found, but every detail it knows is already filled in", Text.IsbnLookupResult("APPLIED", [], []));
    }
}
