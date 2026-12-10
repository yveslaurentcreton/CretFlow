using System.Text;
using CretFlow.Connectors.Flows;
using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Tests.Runs;

// What a run stores of calendar content (REQ-058, REQ-039 third scenario): no body, attendee, organizer or join link
// anywhere in the data directory, subjects and locations only in run items, and nothing of the kind in the link table.
// The synthetic nodes pass the body on as the mirror's description, so it reaches the action and must still not be
// stored. S-028 repeats this over the real shape processor.
public sealed class RunPrivacyTests : IDisposable
{
    private const string Subject = "Contoso quarterly budget review";
    private const string MovedSubject = "Contoso quarterly budget review, moved";
    private const string Location = "Fabrikam meeting room Aurora";
    private const string MovedLocation = "Northwind Traders hall Borealis";
    private const string Body = "Agenda for the synthetic budget review: forecast and staffing.";
    private const string Attendee = "alex@example.com";
    private const string OtherAttendee = "robin@example.org";
    private const string Organizer = "Robin Sample";
    private const string JoinUrl = "https://meet.contoso.example/join/synthetic-meeting-1";

    private static readonly string[] ContentColumns = ["Title", "Subject", "Location", "Description", "Body", "Attendee", "Organizer"];

    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Execute_FixtureEventsWithSubjectsLocationsBodiesAndAttendees_StoresNoBodyOrAttendeeAndSubjectsAndLocationsOnlyInRunItems()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with
        {
            LocationDisplayName = Location,
            Body = new EventBody($"{Body} Attendees: {Attendee}, {OtherAttendee}.", BodyContentType.Text),
            OrganizerName = Organizer,
            IsOrganizer = false,
            AttendeeCount = 2,
            JoinUrl = JoinUrl,
            ResponseRequested = true,
            ResponseStatus = ResponseStatus.NotResponded,
        };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting), SyntheticSource.Upsert(meeting with { SourceKey = "event-2", StartUtc = RunWorld.At(15, 10), EndUtc = RunWorld.At(15, 11) }));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { Subject = MovedSubject, LocationDisplayName = MovedLocation, StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 12) }));

        // Act
        await _world.RunAsync(flowId);
        await _world.RunAsync(flowId);

        // Assert
        Assert.Contains(_world.Target.Requests, request => request.Event?.Description?.Contains(Body, StringComparison.Ordinal) == true);
        var files = Directory.GetFiles(_world.Directory.DataDirectory, "*", SearchOption.AllDirectories);
        Assert.Contains(files, file => file.EndsWith("cretflow.db-wal", StringComparison.Ordinal) || file.EndsWith("cretflow.db", StringComparison.Ordinal));
        foreach (var absent in (string[])[Body, Attendee, OtherAttendee, Organizer, JoinUrl])
        {
            Assert.All(files, file => Assert.False(Contains(file, absent), $"{Path.GetFileName(file)} holds a fixture value it must not hold."));
        }

        string[] runItemColumns = ["RunItemFields.After", "RunItemFields.Before", "RunItems.Title"];
        Assert.Equal(runItemColumns, ColumnsHolding(Subject));
        Assert.Equal(["RunItemFields.After", "RunItems.Title"], ColumnsHolding(MovedSubject));
        Assert.Equal(["RunItemFields.After", "RunItemFields.Before"], ColumnsHolding(Location));
        Assert.Equal(["RunItemFields.After"], ColumnsHolding(MovedLocation));
        Assert.All(ContentColumns, column => Assert.False(SqliteFile.HasColumn(_world.Directory.DatabasePath, "Links", column)));
    }

    private static bool Contains(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    }

    // Every "table.column" of the database whose value contains the text, in ordinal order.
    private List<string> ColumnsHolding(string text)
    {
        using var connection = SqliteFile.Open(_world.Directory.DatabasePath);
        var tables = Strings(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");
        var found = new List<string>();
        foreach (var table in tables)
        {
            foreach (var column in Strings(connection, $"SELECT name FROM pragma_table_info('{table}')"))
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"""SELECT COUNT(*) FROM "{table}" WHERE instr(CAST("{column}" AS TEXT), $text) > 0""";
                command.Parameters.AddWithValue("$text", text);
                if ((long)command.ExecuteScalar()! > 0)
                {
                    found.Add($"{table}.{column}");
                }
            }
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    private static List<string> Strings(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
