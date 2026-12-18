namespace StripWolf.Server.Application.ComicFiles;

/// <summary>
/// A CBZ ready to be sent with another ComicInfo.xml (<see cref="IComicFiles.PrepareComicInfoPatch"/>): the file on disk is never
/// changed; <see cref="Open"/> reads its bytes with the ComicInfo.xml swapped.
/// </summary>
public interface ICbzComicInfoPatch
{
    /// <summary>
    /// The CBZ's ComicInfo.xml as stored (the shallowest one that is no junk, the one the analysis reads), null when it has none
    /// </summary>
    byte[]? ComicInfo { get; }

    /// <summary>
    /// A read-only, seekable stream of the CBZ with <paramref name="comicInfo"/> as its ComicInfo.xml (in the old one's place by name,
    /// else <c>ComicInfo.xml</c> in the root). Every other entry is the file's own bytes; its length is known up front, so a client can
    /// ask for ranges.
    /// </summary>
    Stream Open(byte[] comicInfo);
}
