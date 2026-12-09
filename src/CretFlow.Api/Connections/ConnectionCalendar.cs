namespace CretFlow.Api.Connections;

// A Google calendar that CretFlow created for a connection; part of the connection's aggregate.
internal sealed class ConnectionCalendar
{
    public const int CalendarIdMaximumLength = 1024;
    public const int NameMaximumLength = 100;

    public ConnectionCalendar(string calendarId, string name)
    {
        CalendarId = calendarId;
        Name = name;
    }

    public string CalendarId { get; private set; }

    public string Name { get; private set; }

    public void Rename(string name) => Name = name;
}
