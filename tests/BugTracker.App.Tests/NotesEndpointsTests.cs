using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BugTracker.App.Tests;

public sealed class NotesEndpointsTests
{
    private static Task<HttpResponseMessage> AddAsync(TestApp app, string date, string text)
        => app.Client.PostAsJsonAsync("/api/notes", new { date, text });

    private static async Task<JsonElement> ListAsync(TestApp app)
        => await app.Client.GetFromJsonAsync<JsonElement>("/api/notes");

    [Fact]
    public async Task Notes_AddListDelete()
    {
        await using var app = await TestApp.CreateAsync();
        Assert.Equal(0, (await ListAsync(app)).GetArrayLength());

        var added = await AddAsync(app, "2026-03-01", "switched model");

        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var note = await added.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("switched model", note.GetProperty("text").GetString());
        Assert.Equal("2026-03-01", note.GetProperty("date").GetString());
        var listed = Assert.Single((await ListAsync(app)).EnumerateArray());
        Assert.Equal(note.GetProperty("id").GetInt32(), listed.GetProperty("id").GetInt32());

        var deleted = await app.Client.DeleteAsync($"/api/notes/{note.GetProperty("id").GetInt32()}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, (await ListAsync(app)).GetArrayLength());
    }

    [Fact]
    public async Task Notes_ListedByDate()
    {
        await using var app = await TestApp.CreateAsync();
        await AddAsync(app, "2026-03-05", "later");
        await AddAsync(app, "2026-02-01", "earlier");

        var texts = (await ListAsync(app)).EnumerateArray().Select(n => n.GetProperty("text").GetString()).ToList();

        Assert.Equal(["earlier", "later"], texts);
    }

    [Fact]
    public async Task Notes_Delete_UnknownId_Returns404()
    {
        await using var app = await TestApp.CreateAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.DeleteAsync("/api/notes/999")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Notes_RejectsBlankText(string text)
    {
        await using var app = await TestApp.CreateAsync();

        var response = await AddAsync(app, "2026-03-01", text);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, (await ListAsync(app)).GetArrayLength());
    }

    [Fact]
    public async Task Notes_TextLimit_Is200Characters()
    {
        await using var app = await TestApp.CreateAsync();

        Assert.Equal(HttpStatusCode.Created, (await AddAsync(app, "2026-03-01", new string('x', 200))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(app, "2026-03-01", new string('x', 201))).StatusCode);
    }

    [Theory]
    [InlineData("not-a-date")]
    [InlineData("")]
    public async Task Notes_RejectsBadDate(string date)
    {
        await using var app = await TestApp.CreateAsync();

        var response = await AddAsync(app, date, "text");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Notes_WriteWithoutGuardHeader_IsRejected()
    {
        await using var app = await TestApp.CreateAsync();
        using var bare = app.Create(withHeader: false);

        var response = await bare.PostAsJsonAsync("/api/notes", new { date = "2026-03-01", text = "x" });

        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(0, (await ListAsync(app)).GetArrayLength());
    }
}
