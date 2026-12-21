using Microsoft.AspNetCore.Http.Features;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Identification files for admins (docs/stripwolf-api.md, "Identification file", docs/identification-file.md):
/// <c>GET admin/identification-file</c> (the results stored from uploads), <c>GET admin/identification-file/download</c> (this
/// server's results as a file), <c>POST admin/identification-file</c> (upload a file: the body is the file) and
/// <c>DELETE admin/identification-file</c> (forget the stored results). The file holds codes and imprint text of comics, no accounts
/// or secrets, so an API key may use these like the other admin calls.
/// </summary>
public static class IdentificationFileEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/identification-file").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, KnownIdentificationService known) =>
        {
            var counts = await known.CountAsync(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new IdentificationFileDto(counts.Files, counts.WithBarcode, counts.WithOcr, counts.MatchingBooks, counts.LastImport));
        });

        group.MapGet("/download", (HttpContext context, KnownIdentificationService known, TimeProvider clock) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // written while it is sent: no copy of the whole file in memory or on disk
            return Results.Stream(stream => known.ExportAsync(stream, context.RequestAborted), "application/gzip",
                IdentificationFile.FileName(clock.GetUtcNow().UtcDateTime));
        });

        group.MapPost("", async (HttpContext context, KnownIdentificationService known) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = KnownIdentificationService.MaxUploadBytes;
            }
            KnownImport import;
            try
            {
                import = await known.ImportAsync(context.Request.Body, context.RequestAborted);
            }
            catch (InvalidDataException exception)
            {
                throw new ServiceException(ServiceError.BadRequest, exception.Message);
            }
            return TypedResults.Ok(new IdentificationFileUploadDto(import.Files, import.Lookups, import.Skipped, import.Books));
        });

        group.MapDelete("", async (HttpContext context, KnownIdentificationService known) =>
        {
            await known.ClearAsync(context.RequestAborted);
            return TypedResults.NoContent();
        });
    }
}
