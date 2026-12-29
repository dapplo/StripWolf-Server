using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/overview</c>: what a book screen shows only to admins, in one answer (docs/stripwolf-api.md).
/// It reads the book's file, so it can take longer than <see cref="BookOverviewDto"/>.
/// </summary>
/// <param name="IsbnLookup">Its last ISBN lookup, as <c>GET books/{id}/isbn-lookup</c>; null when never looked up</param>
/// <param name="Barcode">Its barcode, as <c>GET admin/books/{id}/barcode</c>; null when none was found</param>
/// <param name="Ocr">Its OCR search, as <c>GET admin/books/{id}/ocr</c>; null when never searched and it cannot be</param>
/// <param name="FileDetails">Whether its details can go into its file, as <c>GET admin/books/{id}/file-details</c></param>
public sealed record AdminBookOverviewDto(BookIsbnLookupDto? IsbnLookup, BookBarcodeDto? Barcode, BookOcrDto? Ocr, FileDetailsDto? FileDetails);
