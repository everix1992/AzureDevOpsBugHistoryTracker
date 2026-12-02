using System.Globalization;
using BugTracker.Data;

namespace BugTracker.App.Api;

public sealed record NoteRequest(string? Date, string? Text);

public static class NotesEndpoints
{
    private const int MaxTextLength = 200;

    public static void MapNotesEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/api/notes", async (TrackerStore store) => Results.Ok(await store.GetNotesAsync()));

        // Notes are not scan data, so these writes do not wait for the scan gate.
        api.MapPost("/api/notes", async (NoteRequest body, TrackerStore store) =>
        {
            if (!DateOnly.TryParseExact(body.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return Results.BadRequest(new { error = "date must be yyyy-MM-dd." });
            var text = body.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return Results.BadRequest(new { error = "text is required." });
            if (text.Length > MaxTextLength)
                return Results.BadRequest(new { error = $"text must be at most {MaxTextLength} characters." });

            var note = await store.AddNoteAsync(date, text);
            return Results.Created($"/api/notes/{note.Id}", note);
        });

        api.MapDelete("/api/notes/{id:int}", async (int id, TrackerStore store) =>
        {
            if ((await store.GetNotesAsync()).All(n => n.Id != id)) return Results.NotFound(new { error = "Unknown note." });
            await store.DeleteNoteAsync(id);
            return Results.NoContent();
        });
    }
}
