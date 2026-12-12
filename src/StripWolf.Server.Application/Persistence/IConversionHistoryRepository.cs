using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ConversionHistoryRepository</c></summary>
public interface IConversionHistoryRepository
{
    /// <summary>Records a finished conversion (its <see cref="ConversionHistory.Id"/> and <see cref="ConversionHistory.EndedAt"/> are set here)</summary>
    Task AddAsync(ConversionHistory entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// The newest entries of the libraries <paramref name="libraryIds"/>, older than <paramref name="before"/> when set, at most
    /// <paramref name="size"/>
    /// </summary>
    Task<ConversionHistoryPage> ListAsync(IReadOnlyCollection<string> libraryIds, long? before, int size, CancellationToken cancellationToken = default);
}
