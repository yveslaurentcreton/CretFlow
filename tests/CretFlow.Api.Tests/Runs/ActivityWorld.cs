using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Flows.Shape;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The flows of the activity history tests: the scripted trigger feeds fixture events through the real shape processor
// (calendar.shape) into the recording action, so the history holds what a mirror flow records.
internal static class ShapedFlow
{
    public static JsonObject Definition(string detailLevel = CalendarShapeSettings.TitleTimeLocation, int guardMinimum = 20)
    {
        var settings = JsonNode.Parse(new CalendarShapeNodeType().DefaultSettings.GetRawText())!.AsObject();
        settings[CalendarShapeSettings.DetailLevelName] = detailLevel;
        return new JsonObject
        {
            ["nodes"] = new JsonArray
            {
                FlowSeed.Node("source", ScriptedTrigger.TypeKey, null, [], x: 0),
                FlowSeed.Node("shape", CalendarShapeNodeType.TypeKey, null, settings, x: 240),
                FlowSeed.Node("target", RecordingAction.TypeKey, null, [], x: 480),
            },
            ["edges"] = new JsonArray
            {
                new JsonObject { ["from"] = "source", ["to"] = "shape" },
                new JsonObject { ["from"] = "shape", ["to"] = "target" },
            },
            ["settings"] = new JsonObject { ["guard"] = new JsonObject { ["minimum"] = guardMinimum, ["percent"] = 25 } },
        };
    }

    public static async Task<Guid> ActiveAsync(RunWorld world, string name = "Contoso mirror", string detailLevel = CalendarShapeSettings.TitleTimeLocation)
    {
        var flowId = await FlowSeed.FlowAsync(world.Application, Definition(detailLevel), name);
        await world.ChangeFlowAsync(flowId, flow => flow.Enable(world.Clock.GetUtcNow().UtcDateTime));
        return flowId;
    }

    public static Task SetTitleRetentionAsync(RunWorld world, int days) =>
        world.ReadAsync(database => database.FlowDefaults.ExecuteUpdateAsync(setters => setters.SetProperty(defaults => defaults.TitleRetentionDays, days), TestContext.Current.CancellationToken));

    public static async Task ApplyRetentionAsync(RunWorld world)
    {
        await using var scope = world.Application.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplyActivityRetention>().ExecuteAsync(TestContext.Current.CancellationToken);
    }

    // Moves a stored run and its items into the past, as if it ran that much earlier. Tests age what is stored rather
    // than move the fake clock by months, which would fire the lease's renewal timer for every 30 seconds of it and
    // leave the lease expired until a renewal that races the test.
    public static Task AgeRunAsync(RunWorld world, Guid runId, TimeSpan age) => world.ReadAsync(async database =>
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var startedAt = await database.Runs.Where(run => run.Id == runId).Select(run => run.StartedAt).SingleAsync(cancellationToken);
        await database.Runs.Where(run => run.Id == runId).ExecuteUpdateAsync(setters => setters.SetProperty(run => run.StartedAt, startedAt - age), cancellationToken);
        foreach (var item in await database.RunItems.Where(item => item.RunId == runId).Select(item => new { item.Id, item.RecordedAt }).ToListAsync(cancellationToken))
        {
            await database.RunItems.Where(stored => stored.Id == item.Id).ExecuteUpdateAsync(setters => setters.SetProperty(stored => stored.RecordedAt, item.RecordedAt - age), cancellationToken);
        }

        return 0;
    });

    // An invitation the owner has not answered yet.
    public static Connectors.Flows.CalendarEvent Invitation(string sourceKey, string subject, DateTime startUtc) =>
        SyntheticSource.Event(sourceKey, subject, startUtc) with
        {
            IsOrganizer = false,
            ResponseRequested = true,
            ResponseStatus = Connectors.Flows.ResponseStatus.NotResponded,
        };
}

internal static class HistoryApi
{
    public static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    public static async Task<List<JsonElement>> EntriesAsync(Browser browser, string query = "") =>
        [.. (await GetAsync(browser, "/api/runs" + query)).GetProperty("entries").EnumerateArray()];

    public static List<string?> Strings(JsonElement array, string property) =>
        [.. array.EnumerateArray().Select(element => element.GetProperty(property).GetString())];
}

// Searches of the data directory for stored calendar content (REQ-058).
internal static class StoredContent
{
    // Whether the bytes of the file hold the text, whatever the file is: the database, its -wal and -shm, backups. A
    // -wal file that a checkpoint removed after it was listed holds nothing any more; its pages are in the database.
    public static bool FileContains(string path, string text)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
        }
        catch (FileNotFoundException) when (path.EndsWith("-wal", StringComparison.Ordinal) || path.EndsWith("-shm", StringComparison.Ordinal))
        {
            return false;
        }
    }

    // Whether the bytes of a data file that DataFiles.Read took hold the text.
    public static bool Contains(DataFile file, string text) => file.Content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;

    // Every "table.column" of the database whose value contains the text, in ordinal order.
    public static List<string> ColumnsHolding(TestDirectory directory, string text)
    {
        using var connection = SqliteFile.Open(directory.DatabasePath);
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
