using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>capabilities</c>: what this server can do and its limits, so an app asks for nothing it does not have</summary>
public static class CapabilitiesEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.Prefix);

        group.MapGet("/capabilities", async (HttpContext context, StripWolfOptions options, UploadService uploads, ITextRecognition ocrEngine, IPdfRenderer pdf, HomeCertificate home) =>
        {
            var targets = await uploads.UploadLibrariesAsync(context.CurrentUser(), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            List<string> features = pdf.CanRender
                    ? [StripWolfFeatures.Sync, StripWolfFeatures.SeriesBooks, StripWolfFeatures.ThumbnailBatch, StripWolfFeatures.ReadProgressBatch, StripWolfFeatures.Uploads,
                        StripWolfFeatures.PdfPages, StripWolfFeatures.CbzConversion, StripWolfFeatures.Pairing, StripWolfFeatures.LibraryStats,
                        StripWolfFeatures.Duplicates, StripWolfFeatures.BarcodeIsbn, StripWolfFeatures.IsbnLookup, StripWolfFeatures.Shelves]
                    : [StripWolfFeatures.Sync, StripWolfFeatures.SeriesBooks, StripWolfFeatures.ThumbnailBatch, StripWolfFeatures.ReadProgressBatch, StripWolfFeatures.Uploads,
                        StripWolfFeatures.CbzConversion, StripWolfFeatures.Pairing, StripWolfFeatures.LibraryStats, StripWolfFeatures.Duplicates,
                        StripWolfFeatures.BarcodeIsbn, StripWolfFeatures.IsbnLookup, StripWolfFeatures.Shelves];
            if (ocrEngine.IsAvailable)
            {
                features.Add(StripWolfFeatures.OcrIsbn);
            }
            features.Add(StripWolfFeatures.ServerSync);
            features.Add(StripWolfFeatures.Imports);
            features.Add(StripWolfFeatures.RepeatedPages);
            features.Add(StripWolfFeatures.UploadCheck);
            features.Add(StripWolfFeatures.Covers);
            features.Add(StripWolfFeatures.RecentLists);
            features.Add(StripWolfFeatures.PageBookmarks);
            features.Add(StripWolfFeatures.ReadingMarks);
            features.Add(StripWolfFeatures.ReadingHistory);
            features.Add(StripWolfFeatures.ListRows);
            return TypedResults.Ok(new CapabilitiesDto(
                StripWolfCapabilities.ServerName,
                ServerVersion.Current,
                1,
                features,
                new CapabilitiesLimitsDto(ISyncRepository.DefaultLimit, SyncEndpoints.MaxLimit, ThumbnailBatchEndpoints.MaxItems, ReadProgressEndpoints.MaxItems, options.ThumbnailUploadMaxBytes),
                new UploadCapabilitiesDto(targets.Select(library => library.Id).ToList(), uploads.MaxBytes, uploads.ChunkBytes, Math.Max(1, options.UploadSessionsPerUser)),
                PairingEndpoints.PublicUrl(options),
                home.KeyHash));
        });
    }
}
