using StripWolf.Formats.Identifiers;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>The issue UPCs kept in <c>book_gtin</c> (docs/isbn-lookup.md, "UPC lookup")</summary>
internal static class UpcSql
{
    /// <summary>
    /// A <c>book_gtin</c> row (alias g) that is a North American issue UPC: EAN-13 + 5-digit add-on (19 characters with the <c>+</c>)
    /// whose EAN-13 starts with 0 or 1, as on US comics. Other codes with a 5-digit add-on (a European periodical's ISSN 977 or a
    /// national product code) group duplicates but no catalogue knows them. Matches <c>IssueCodes.IsUpc</c>.
    /// </summary>
    internal const string IsUpc = "(length(g.gtin) = 19 AND substr(g.gtin, 1, 1) IN ('0', '1'))";

    /// <summary>The book (alias b) has an issue UPC in <c>book_gtin</c> from a source <paramref name="sourceCondition"/> (on the alias g)</summary>
    internal static string BookHasUpc(string sourceCondition) =>
        $"EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND {sourceCondition} AND {IsUpc})";

    /// <summary>
    /// The book (alias b) has a code in <c>book_gtin</c> from a source <paramref name="sourceCondition"/> (on the alias g): a code that
    /// names this one issue or product (<c>Gtin.DuplicateKey</c>: a UPC or periodical code only with its add-on, a shop's EAN-13), so
    /// the book is identified without an ISBN
    /// </summary>
    internal static string BookHasCode(string sourceCondition) =>
        $"EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND {sourceCondition})";
}
