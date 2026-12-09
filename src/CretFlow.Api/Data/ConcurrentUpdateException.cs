namespace CretFlow.Api.Data;

// A save that found a row changed by another save since it was read, through a concurrency token of the mapping.
internal sealed class ConcurrentUpdateException(Exception innerException)
    : Exception("Another save changed the row since it was read.", innerException);
