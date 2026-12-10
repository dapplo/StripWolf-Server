using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Memory;

namespace StripWolf.Server.Core.Images;

/// <summary>ImageSharp configurations tuned for low memory use (a NAS).</summary>
internal static class ImageSharpConfigurations
{
    /// <summary>Pool size of the shared configuration used for format detection and identification (no full decodes).</summary>
    private const int DetectionPoolMegabytes = 4;

    private static readonly Lazy<Configuration> LazyDetection = new(() => Create(DetectionPoolMegabytes));

    /// <summary>Configuration for detection/identification only: a small pool, since nothing is decoded with it.</summary>
    public static Configuration Detection => LazyDetection.Value;

    /// <summary>Decoder options for detection and identification: skip metadata, first frame only.</summary>
    public static DecoderOptions DetectionOptions { get; } = new() { Configuration = Detection, SkipMetadata = true, MaxFrames = 1 };

    /// <summary>
    /// A copy of the default configuration (all built-in formats) with its own pooled allocator, whose pool is capped at
    /// <paramref name="maximumPoolSizeMegabytes"/>: ImageSharp's default pool can grow with the machine's memory.
    /// </summary>
    public static Configuration Create(int maximumPoolSizeMegabytes)
    {
        var configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            MaximumPoolSizeMegabytes = Math.Max(0, maximumPoolSizeMegabytes),
        });
        return configuration;
    }
}
