namespace CretFlow.Api.Data;

internal interface IUnitOfWork
{
    // Throws ConcurrentUpdateException when a row with a concurrency token was changed since it was read.
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    // Forgets every change and every row read, so the next read sees the database as it is now.
    void DiscardChanges();
}
