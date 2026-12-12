using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Server.Core.Lookup;

/// <summary>
/// An SRU server answers a query it cannot run (an index or record schema that was renamed or removed) with a diagnostic instead of
/// records. That is not "the ISBN is unknown" but a sign that the interface changed, so it counts as an unreadable answer.
/// </summary>
public static class SruDiagnostics
{
    /// <summary>Throws <see cref="XmlException"/> with the diagnostic's message when the SRU answer holds one</summary>
    public static void ThrowIfAny(XDocument document)
    {
        var diagnostic = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "diagnostic");
        if (diagnostic is null)
        {
            return;
        }
        string? Part(string name) => diagnostic.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
        var text = string.Join(" ", new[] { Part("uri"), Part("message"), Part("details") }.Where(t => !string.IsNullOrEmpty(t)));
        throw new XmlException("SRU diagnostic: " + (text.Length > 200 ? text[..200] : text));
    }
}
