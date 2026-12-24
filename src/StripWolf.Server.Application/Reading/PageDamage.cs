namespace StripWolf.Server.Application.Reading;

/// <summary>Tells damaged bytes in a book's file from every other reason why a page cannot be read (docs/architecture.md, "Damaged pages")</summary>
public static class PageDamage
{
    /// <summary>
    /// True when the exception of reading an archive entry means that its bytes are damaged: not for an encrypted or multi-volume
    /// archive or an exceeded limit, and not when the disk or the network failed
    /// </summary>
    public static bool Is(Exception exception) => exception is InvalidDataException
        || exception is ArchiveException and not ArchiveEncryptedException and not ArchiveMultiVolumeException and not ArchiveLimitExceededException;

    /// <summary>What is recorded for a damaged page: the entry when it is known, and what went wrong</summary>
    public static DamagedPage Describe(int number, string? entryName, Exception exception) =>
        new(number, string.IsNullOrEmpty(entryName) ? exception.Message : $"{entryName}: {exception.Message}");
}
