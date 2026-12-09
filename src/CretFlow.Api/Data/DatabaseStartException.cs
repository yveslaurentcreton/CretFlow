namespace CretFlow.Api.Data;

internal sealed class DatabaseStartException : Exception
{
    public DatabaseStartException()
    {
    }

    public DatabaseStartException(string message)
        : base(message)
    {
    }

    public DatabaseStartException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
