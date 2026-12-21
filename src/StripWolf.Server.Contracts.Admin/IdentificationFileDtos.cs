namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// The identification results taken from uploaded identification files (<c>GET /api/stripwolf/v1/admin/identification-file</c>,
/// docs/identification-file.md)
/// </summary>
/// <param name="Files">Book files the server knows results of from uploads</param>
/// <param name="WithBarcode">Of those, files with a barcode search result</param>
/// <param name="WithOcr">Of those, files with an OCR result</param>
/// <param name="MatchingBooks">Books whose file is one of them (they take the results over where their library searches)</param>
/// <param name="LastUpload">When a file was last uploaded (UTC), null without stored results</param>
public sealed record IdentificationFileDto(int Files, int WithBarcode, int WithOcr, int MatchingBooks, DateTime? LastUpload);

/// <summary>What an upload did (<c>POST /api/stripwolf/v1/admin/identification-file</c>)</summary>
/// <param name="Files">Book files read from the upload</param>
/// <param name="Lookups">Catalogue answers added to the server's cache</param>
/// <param name="Skipped">Lines of the file that were not valid (left out)</param>
/// <param name="Books">Books that took results over at once; books scanned later take theirs over before their search</param>
public sealed record IdentificationFileUploadDto(int Files, int Lookups, int Skipped, int Books);
