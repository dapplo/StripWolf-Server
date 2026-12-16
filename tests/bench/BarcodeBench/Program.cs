// Barcode benchmark: generates back cover pages (JPEG) with and without an EAN-13, then decodes each page as greyscale at several
// longest edges and searches it with ComicBarcodes. Reports the detection rate, wrong reads and the time per page (decode +
// search, one thread). Usage: dotnet run -c Release --project tests/bench/BarcodeBench -- [pages=200] [edges=1000,1200,1400,1600,2000,0]
// (0: full size, no reduction). Also reports the managed bytes allocated per page while decoding and searching (the pages
// themselves are generated up front).
// Real pages: `-- dir=<folder> [edges]` reads every file of the folder as a page and compares with <folder>/expected.json
// ({"<file name>": "<13 digits>"}; pages not listed count as pages without a barcode), for pages downloaded from a library.
using System.Diagnostics;
using System.Text.Json;
using StripWolf.Barcodes;
using StripWolf.Server.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Tests.Shared;

var folder = args.Length > 0 && args[0].StartsWith("dir=", StringComparison.Ordinal) ? args[0][4..] : null;
var count = folder is null && args.Length > 0 ? int.Parse(args[0]) : 200;
var edges = (args.Length > 1 ? args[1] : "1000,1400,1800,2400,0").Split(',').Select(int.Parse).ToArray();

var random = new Random(42);
var pages = new List<(byte[] Jpeg, string? Code, string Label)>();
if (folder is not null)
{
    var expectedPath = Path.Combine(folder, "expected.json");
    var expected = File.Exists(expectedPath)
        ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(expectedPath)) ?? []
        : [];
    foreach (var file in Directory.GetFiles(folder).Where(f => !f.EndsWith(".json", StringComparison.Ordinal)).Order())
    {
        var name = Path.GetFileName(file);
        pages.Add((File.ReadAllBytes(file), expected.GetValueOrDefault(name), name));
    }
    count = 0;
}
(int W, int H)[] sizes = [(1200, 1800), (1600, 2400), (1988, 3056), (2480, 3508), (3976, 6112)];
var positions = Enum.GetValues<TestBarcodes.Position>();
for (var i = 0; i < count; i++)
{
    var (w, h) = sizes[random.Next(sizes.Length)];
    var has = random.NextDouble() >= 0.2;
    // printed barcodes are 80 % to 100 % of the nominal 0.33 mm module: about 3 to 4 px at 300 dpi (a 1988 × 3056 comic page);
    // smaller scans have less, 600 dpi scans twice as much
    var module = Math.Max(1, (int)Math.Round(w / 1988.0 * (3 + random.NextDouble() * 1.5)));
    var degrees = random.NextDouble() < 0.1 ? 90f : (float)(random.NextDouble() * 6 - 3);
    var quality = random.Next(55, 92);
    var noise = random.Next(0, 25);
    var position = positions[random.Next(positions.Length)];
    string? code = null;
    if (has)
    {
        var prefix = random.NextDouble() < 0.85 ? (random.Next(2) == 0 ? "978" : "979") : "400";
        var body = prefix + string.Concat(Enumerable.Range(0, 9).Select(_ => random.Next(10)));
        code = TestBarcodes.WithCheckDigit(body);
    }
    pages.Add((TestBarcodes.BackCover(code, w, h, module, position, degrees, quality, seed: i, noise: noise), code,
        $"{w}x{h} m{module} {degrees:0.0}° q{quality} n{noise} {position}"));
}
Console.WriteLine($"{pages.Count} pages, {pages.Count(p => p.Code is not null)} with a barcode, {pages.Average(p => p.Jpeg.Length) / 1024:0} KB average");

using var images = new ImageService(new ImageServiceOptions { MaxConcurrency = 1 });
// warm up
foreach (var page in pages.Take(5))
{
    await images.ReadLuminanceAsync(new MemoryStream(page.Jpeg), 1400, ComicBarcodes.Find);
}

Console.WriteLine("| Longest edge | Found | Missed | Wrong | No barcode, nothing found | ms per page (median) | ms per page (mean) | ms (p95) | Managed KiB allocated per page |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
foreach (var edge in edges)
{
    int found = 0, missed = 0, wrong = 0, clean = 0;
    var times = new List<double>();
    var misses = new List<string>();
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    foreach (var page in pages)
    {
        var watch = Stopwatch.StartNew();
        var result = await images.ReadLuminanceAsync(new MemoryStream(page.Jpeg), edge == 0 ? 100_000 : edge, ComicBarcodes.Find);
        times.Add(watch.Elapsed.TotalMilliseconds);
        if (page.Code is null)
        {
            if (result is null) clean++;
            else
            {
                wrong++;
                misses.Add($"found {result.Code} on a page without a barcode");
            }
        }
        else if (result is null)
        {
            missed++;
            misses.Add(page.Label);
        }
        else if (result.Code == page.Code) found++;
        else
        {
            wrong++;
            misses.Add($"wrong {result.Code} for {page.Code}: {page.Label}");
        }
    }
    var allocated = (GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore) / 1024.0 / pages.Count;
    times.Sort();
    var withCode = pages.Count(p => p.Code is not null);
    Console.WriteLine($"| {(edge == 0 ? "full size" : edge.ToString())} | {found} of {withCode} ({100.0 * found / withCode:0.0} %) | {missed} | {wrong} | {clean} of {pages.Count - withCode} | {times[times.Count / 2]:0.0} | {times.Average():0.0} | {times[(int)(times.Count * 0.95)]:0.0} | {allocated:0} |");
    if (Environment.GetEnvironmentVariable("SHOW_MISSES") == "1")
    {
        foreach (var miss in misses)
        {
            Console.WriteLine("   missed: " + miss);
        }
    }
}
