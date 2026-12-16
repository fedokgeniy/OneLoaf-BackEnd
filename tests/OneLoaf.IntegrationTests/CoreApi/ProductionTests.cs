using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OneLoaf.CoreApi.Application.Batches;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.CoreApi.Application.History;
using OneLoaf.CoreApi.Application.Recipes;
using OneLoaf.CoreApi.Application.Starters;
using OneLoaf.Domain;
using OneLoaf.IntegrationTests.Infrastructure;
using OneLoaf.Messaging;
using RabbitMQ.Client;

namespace OneLoaf.IntegrationTests.CoreApi;

/// <summary>Production planning, stage execution, starters and history end to end (US-20 - US-33, US-36).</summary>
[Collection(ApiTestGroup.Name)]
public sealed class ProductionTests(ApiFixture fixture)
{
    private const string Batches = "/api/v1/batches";

    private static readonly DateTimeOffset Start = new(2030, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static int _week;

    private static DateTimeOffset NextStart() => Start.AddDays(7 * Interlocked.Increment(ref _week));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BatchRequest AnnaBatch(string name, int loaves = 3) =>
        new(name, NextStart(), [new(Seed.R1, loaves, null, false)], new DateOnly(2026, 11, 15));

    [Fact]
    public async Task US17_US19_Preview_SplitsKneadingAndBakingIntoLoadsOfTheEquipment()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var start = new DateTimeOffset(2031, 5, 5, 6, 0, 0, TimeSpan.Zero);
        var request = new BatchRequest("Ten loaves", start, [new(Seed.R1, 10)], new DateOnly(2026, 11, 15));

        var preview = await (await anna.PostAsJsonAsync($"{Batches}/preview", request, CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();

        var item = Assert.Single(preview.Items);
        var kneads = item.Stages.Where(s => s.DoughWeightG is not null).ToList();
        var loads = item.Stages.Where(s => s.Loaves is not null).ToList();
        Assert.Equal(3, item.KneadingCycles);
        Assert.Equal(3, kneads.Count);
        Assert.All(kneads, s => Assert.Equal("Mixer", s.EquipmentName));
        Assert.Equal([4, 4, 2], loads.Select(s => s.Loaves!.Value));
        Assert.Equal([1, 2, 3], loads.Select(s => s.LoadNo!.Value));
        Assert.All(loads, s => Assert.Equal(3, s.LoadCount));
        Assert.Equal(loads[0].PlannedEndMinAt, loads[1].PlannedStartAt);
        Assert.Equal(loads[1].PlannedEndMinAt, loads[2].PlannedStartAt);
        Assert.Equal(loads[2].PlannedEndMinAt, preview.PlannedReadyFrom);
        Assert.Equal(9, item.Stages.Count);
    }

    [Fact]
    public async Task BatchIngredients_AreTheRecipeScaledToTheLoavesOfTheBatch()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("Ingredients check"), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();

        var ingredients = await (await anna.GetAsync(new Uri($"{Batches}/{batch.Id}/ingredients", UriKind.Relative), Ct)).ReadAsync<BatchIngredientsDto>();
        var scaled = await (await anna.GetAsync(new Uri($"/api/v1/recipes/{Seed.R1}/scaled?loaves=3", UriKind.Relative), Ct)).ReadAsync<ScaledRecipeDto>();

        var item = Assert.Single(ingredients.Items);
        Assert.Equal(batch.Items[0].Id, item.ItemId);
        Assert.NotEmpty(item.Ingredients);
        Assert.Equal(scaled.Ingredients, item.Ingredients);
        Assert.Contains(batch.Items[0].Stages, s => !string.IsNullOrEmpty(s.Instructions));
    }

    [Fact]
    public async Task StageMedia_OfARecipeStage_IsShownInTheBatchAndPlayedThroughASignedLink()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        using var visitor = fixture.Api.CreateClient();
        var recipe = await (await anna.GetAsync(new Uri($"/api/v1/recipes/{Seed.R1}", UriKind.Relative), Ct)).ReadAsync<RecipeDto>();
        var stage = recipe.Stages[0];
        byte[] clip = [0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32, 0, 0, 0, 0, 0x6D, 0x70, 0x34, 0x32, 0x69, 0x73, 0x6F, 0x6D];
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(clip);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
        form.Add(file, "file", "fold.mp4");
        form.Add(new StringContent("How to fold"), "caption");

        using var uploaded = await anna.PostAsync(new Uri($"/api/v1/recipe-stages/{stage.LineId}/media", UriKind.Relative), form, Ct);
        Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Ct));
        var media = await uploaded.ReadAsync<StageMediaDto>();
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("Media check"), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var link = await (await anna.PostAsync(new Uri($"{media.Url}/link", UriKind.Relative), null, Ct)).ReadAsync<StageMediaLinkDto>();
        using var range = new HttpRequestMessage(HttpMethod.Get, new Uri(link.Url, UriKind.Relative));
        range.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 7);
        using var played = await visitor.SendAsync(range, Ct);
        using var forged = await visitor.GetAsync(new Uri($"{media.Url}/stream?expires=9999999999&signature=00", UriKind.Relative), Ct);
        using var deleted = await anna.DeleteAsync(new Uri(media.Url, UriKind.Relative), Ct);

        Assert.Equal((StageMediaDto.Video, "How to fold"), (media.Kind, media.Caption));
        Assert.Contains(batch.Items[0].Stages, s => s.Media is [{ Id: var id }] && id == media.Id);
        Assert.Equal(HttpStatusCode.PartialContent, played.StatusCode);
        Assert.Equal("video/mp4", played.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, forged.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task US20_CreateBatch_PlanFromTheDatabase()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);

        using var response = await anna.PostAsJsonAsync(Batches, AnnaBatch("Plan check"), CoreApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var batch = await response.ReadAsync<BatchDto>();
        Assert.Equal(BatchStatus.Planned, batch.Status);
        Assert.Equal(11.22m, batch.TotalCost);
        var item = Assert.Single(batch.Items);
        Assert.Equal(5, item.Stages.Count);
        Assert.Equal(300m, item.StarterAmountG);
        Assert.Equal(1, item.KneadingCycles);
        Assert.Equal(batch.PlannedStartAt.AddHours(14), batch.PlannedReadyFrom);
        Assert.Equal(batch.PlannedStartAt.AddHours(16), batch.PlannedReadyTo);
        Assert.Equal($"{Batches}/{batch.Id}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task US34_Preview_ReturnsThePlanWithoutSaving()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);

        var preview = await (await anna.PostAsJsonAsync($"{Batches}/preview", AnnaBatch("Preview only"), CoreApiFactory.Json, Ct))
            .ReadAsync<BatchDto>();
        var calendar = await (await anna.GetAsync($"{Batches}?pageSize=100", Ct)).ReadAsync<PagedResult<BatchSummaryDto>>();

        Assert.Equal(Guid.Empty, preview.Id);
        Assert.Equal(11.22m, preview.TotalCost);
        Assert.Equal(5, preview.Items[0].Stages.Count);
        Assert.DoesNotContain(calendar.Items, b => b.Name == "Preview only");
    }

    [Fact]
    public async Task PauseAndComments_RunningBatch_StopsTheClockAndKeepsTheNotes()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("Paused", 2), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var stage = $"{Batches}/{batch.Id}/stages/{batch.Items[0].Stages[0].Id}";

        using var pausePlanned = await anna.PostAsync($"{Batches}/{batch.Id}/pause", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, pausePlanned.StatusCode);
        using var commentPlanned = await anna.PostAsJsonAsync($"{Batches}/{batch.Id}/comments", new BatchCommentRequest("Too early"), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, commentPlanned.StatusCode);

        var started = await (await anna.PostAsJsonAsync($"{stage}/start", new StageActionRequest(), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var paused = await (await anna.PostAsync($"{Batches}/{batch.Id}/pause", null, Ct)).ReadAsync<BatchDto>();
        Assert.NotNull(paused.PausedAt);
        Assert.Equal(BatchStatus.InProgress, paused.Status);

        using var completeWhilePaused = await anna.PostAsJsonAsync($"{stage}/complete", new StageActionRequest(), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, completeWhilePaused.StatusCode);

        var comment = await (await anna.PostAsJsonAsync($"{Batches}/{batch.Id}/comments", new BatchCommentRequest(" Dough is slow "),
            CoreApiFactory.Json, Ct)).ReadAsync<BatchCommentDto>();
        Assert.Equal("Dough is slow", comment.Text);
        using var boris = fixture.CreateClientAs(Seed.Boris);
        using var foreign = await boris.PutAsJsonAsync($"{Batches}/{batch.Id}/comments/{comment.Id}", new BatchCommentRequest("Mine now"), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var edited = await (await anna.PutAsJsonAsync($"{Batches}/{batch.Id}/comments/{comment.Id}", new BatchCommentRequest("Dough is fine"),
            CoreApiFactory.Json, Ct)).ReadAsync<BatchCommentDto>();
        Assert.Equal("Dough is fine", edited.Text);
        Assert.Equal("Dough is fine", Assert.Single((await anna.GetFromJsonAsync<BatchDto>($"{Batches}/{batch.Id}", CoreApiFactory.Json, Ct))!.Comments!).Text);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var resumed = await (await anna.PostAsync($"{Batches}/{batch.Id}/resume", null, Ct)).ReadAsync<BatchDto>();
        Assert.Null(resumed.PausedAt);
        var shift = resumed.Items[0].Stages[0].PlannedEndMaxAt - started.Items[0].Stages[0].PlannedEndMaxAt;
        Assert.InRange(shift, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.Equal(shift, resumed.Items[0].Stages[1].PlannedStartAt - started.Items[0].Stages[1].PlannedStartAt);
        Assert.Equal(shift, resumed.PlannedReadyTo!.Value - started.PlannedReadyTo!.Value);
        Assert.InRange(resumed.Items[0].Stages[0].PausedSeconds, 1, 60);

        using var deleted = await anna.DeleteAsync($"{Batches}/{batch.Id}/comments/{comment.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await anna.GetFromJsonAsync<BatchDto>($"{Batches}/{batch.Id}", CoreApiFactory.Json, Ct))!.Comments!);

        await (await anna.PostAsync($"{Batches}/{batch.Id}/pause", null, Ct)).ReadAsync<BatchDto>();
        using var cancelled = await anna.PostAsync($"{Batches}/{batch.Id}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
    }

    [Fact]
    public async Task US23_US24_US21_US31_US32_FullBatchLifecycle()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("Lifecycle", 2), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var stages = batch.Items[0].Stages;
        string Stage(int index) => $"{Batches}/{batch.Id}/stages/{stages[index].Id}";

        // US-21: change the second stage for this batch only, then reset it to the recipe values.
        var changed = await (await anna.PatchAsJsonAsync(Stage(1), new StageDurationRequest(stages[1].PlannedMinMinutes + 30,
            stages[1].PlannedMaxMinutes + 30), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        Assert.True(changed.Items[0].Stages[1].IsOverridden);
        Assert.Equal(batch.PlannedReadyTo!.Value.AddMinutes(30), changed.PlannedReadyTo);
        var reset = await (await anna.PostAsync($"{Stage(1)}/reset", null, Ct)).ReadAsync<BatchDto>();
        Assert.False(reset.Items[0].Stages[1].IsOverridden);
        Assert.Equal(batch.PlannedReadyTo, reset.PlannedReadyTo);

        var started = await (await anna.PostAsJsonAsync($"{Stage(0)}/start", new StageActionRequest(26m, null), CoreApiFactory.Json, Ct))
            .ReadAsync<BatchDto>();
        Assert.Equal(BatchStatus.InProgress, started.Status);
        var running = started.Items[0].Stages[0];
        Assert.Equal(StageStatus.Running, running.Status);
        Assert.Equal(running.ActualStartAt!.Value.AddMinutes(running.PlannedMaxMinutes), running.PlannedEndMaxAt);
        Assert.Equal(running.PlannedEndMinAt, started.Items[0].Stages[1].PlannedStartAt);

        using var startAgain = await anna.PostAsJsonAsync($"{Stage(0)}/start", new StageActionRequest(), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, startAgain.StatusCode);

        // US-24: "+30 min" shifts the ready window.
        var extended = await (await anna.PostAsJsonAsync($"{Stage(0)}/extend", new ExtendStageRequest(30), CoreApiFactory.Json, Ct))
            .ReadAsync<BatchDto>();
        Assert.Equal(30, extended.Items[0].Stages[0].ExtendedMinutes);
        Assert.Equal(started.PlannedReadyTo!.Value.AddMinutes(30), extended.PlannedReadyTo);

        var completedStage = await (await anna.PostAsJsonAsync($"{Stage(0)}/complete", new StageActionRequest(null, "ok"), CoreApiFactory.Json, Ct))
            .ReadAsync<BatchDto>();
        Assert.Equal(StageStatus.Done, completedStage.Items[0].Stages[0].Status);
        Assert.Equal(StageStatus.Running, completedStage.Items[0].Stages[1].Status);
        Assert.Equal(completedStage.Items[0].Stages[0].ActualEndAt, completedStage.Items[0].Stages[1].ActualStartAt);

        using var replanStarted = await anna.PutAsJsonAsync($"{Batches}/{batch.Id}", AnnaBatch("Too late"), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, replanStarted.StatusCode);

        using var broker = await fixture.ConnectToBrokerAsync();
        await using var channel = await broker.CreateChannelAsync(cancellationToken: Ct);
        await channel.ExchangeDeclareAsync(Exchanges.Events, ExchangeType.Topic, durable: true, cancellationToken: Ct);
        var queue = (await channel.QueueDeclareAsync(cancellationToken: Ct)).QueueName;
        await channel.QueueBindAsync(queue, Exchanges.Events, RoutingKeys.BatchCompleted, cancellationToken: Ct);

        var finished = completedStage;
        for (var i = 1; i < stages.Count; i++)
        {
            finished = await (await anna.PostAsJsonAsync($"{Stage(i)}/complete", new StageActionRequest(), CoreApiFactory.Json, Ct))
                .ReadAsync<BatchDto>();
        }

        Assert.Equal(BatchStatus.Done, finished.Status);
        var completion = new CompleteBatchResponse(finished.BakeRecordId);
        Assert.NotNull(completion.BakeRecordId);

        var message = await WaitForMessageAsync(channel, queue);
        using (var json = JsonDocument.Parse(message))
        {
            Assert.Equal(batch.Id, json.RootElement.GetProperty("batchId").GetGuid());
        }

        using var completeAgain = await anna.PostAsync($"{Batches}/{batch.Id}/complete", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, completeAgain.StatusCode);

        // US-32: rating and comment; US-36: stage log; statistics.
        var recordUrl = $"/api/v1/bake-records/{completion.BakeRecordId}";
        var rated = await (await anna.PatchAsJsonAsync(recordUrl, new UpdateBakeRecordRequest(4, "Open crumb"), CoreApiFactory.Json, Ct))
            .ReadAsync<BakeRecordDto>();
        Assert.Equal((short)4, rated.Rating);
        Assert.Equal(2, rated.TotalLoaves);
        var log = await (await anna.GetAsync($"{recordUrl}/stage-log", Ct)).ReadAsync<List<StageLogEntryDto>>();
        Assert.Equal(5, log.Count);
        Assert.Equal(StageStatus.Done, log[0].StageStatus);
        var analysed = await (await anna.PutAsJsonAsync($"{recordUrl}/analysis", new SaveAnalysisRequest("Bulk ran long."), CoreApiFactory.Json, Ct))
            .ReadAsync<BakeRecordDto>();
        Assert.Equal("Bulk ran long.", analysed.AssistantAnalysis);
        var statistics = await (await anna.GetAsync("/api/v1/bake-records/statistics", Ct)).ReadAsync<List<BakeStatisticsDto>>();
        Assert.Contains(statistics, s => s.RecipeId == Seed.R1);
        var history = await (await anna.GetAsync($"/api/v1/bake-records?recipeId={Seed.R1}&minRating=4", Ct))
            .ReadAsync<PagedResult<BakeRecordSummaryDto>>();
        Assert.Contains(history.Items, r => r.Id == completion.BakeRecordId);
    }

    [Fact]
    public async Task US23_ClockTick_EndsOverdueStagesStartsTheNextAndCompletesTheBatch()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("By the clock", 1), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var first = batch.Items[0].Stages[0];
        var started = await (await anna.PostAsJsonAsync($"{Batches}/{batch.Id}/stages/{first.Id}/start", new StageActionRequest(), CoreApiFactory.Json, Ct))
            .ReadAsync<BatchDto>();
        var firstEnd = started.Items[0].Stages[0].PlannedEndMaxAt;

        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBatchRepository>();

        Assert.DoesNotContain(await repository.AdvanceAsync(firstEnd.AddSeconds(-1), Ct), c => c.BatchId == batch.Id);
        Assert.DoesNotContain(await repository.AdvanceAsync(firstEnd, Ct), c => c.BatchId == batch.Id);
        var afterOne = await (await anna.GetAsync($"{Batches}/{batch.Id}", Ct)).ReadAsync<BatchDto>();
        Assert.Equal(StageStatus.Done, afterOne.Items[0].Stages[0].Status);
        Assert.Equal(firstEnd, afterOne.Items[0].Stages[0].ActualEndAt);
        Assert.Equal(StageStatus.Running, afterOne.Items[0].Stages[1].Status);
        Assert.Equal(firstEnd, afterOne.Items[0].Stages[1].ActualStartAt);

        var completed = await repository.AdvanceAsync(afterOne.PlannedReadyTo!.Value, Ct);
        var done = await (await anna.GetAsync($"{Batches}/{batch.Id}", Ct)).ReadAsync<BatchDto>();
        Assert.Equal(done.BakeRecordId, Assert.Single(completed, c => c.BatchId == batch.Id).BakeRecordId);
        Assert.Equal(BatchStatus.Done, done.Status);
        Assert.All(done.Items[0].Stages, s => Assert.Equal(StageStatus.Done, s.Status));
        Assert.NotNull(done.BakeRecordId);

        await using var connection = await fixture.OpenAppConnectionAsync();
        await using var count = new NpgsqlCommand("""
            SELECT count(*), count(*) FILTER (WHERE r.status = 'scheduled' AND r.message LIKE '%is ready%')
            FROM reminders r JOIN batch_stages bs ON bs.id = r.batch_stage_id
            JOIN batch_items bi ON bi.id = bs.batch_item_id
            WHERE bi.batch_id = @batch AND r.kind = 'stage_start'
            """, connection);
        count.Parameters.AddWithValue("batch", batch.Id);
        await using var reader = await count.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(done.Items[0].Stages.Count, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt64(1));
    }

    [Fact]
    public async Task Cancel_PlannedBatch_ThenNotAllowedAgain()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("To cancel", 1), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();

        using var cancel = await anna.PostAsync($"{Batches}/{batch.Id}/cancel", null, Ct);
        using var again = await anna.PostAsync($"{Batches}/{batch.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task US22_KneadingPlan_MergesItemsOfTheSameDough()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        var request = new BatchRequest("Two of the same", NextStart(), [new(Seed.R1, 3), new(Seed.R1, 2)], new DateOnly(2026, 11, 15));
        var batch = await (await anna.PostAsJsonAsync(Batches, request, CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();

        var plan = await (await anna.GetAsync($"{Batches}/{batch.Id}/kneading-plan", Ct)).ReadAsync<KneadingPlanDto>();

        var group = Assert.Single(plan.Groups);
        Assert.Equal(5, group.Loaves);
        Assert.Equal(4800m, group.DoughWeightG);
        Assert.Equal(2, group.SeparateCycles);
        Assert.Equal(2, group.MergedCycles);
    }

    [Fact]
    public async Task Batch_InvalidInputAndForeignRecipe_Return400()
    {
        using var boris = fixture.CreateClientAs(Seed.Boris);

        using var empty = await boris.PostAsJsonAsync(Batches, new BatchRequest("Empty", Start, []), CoreApiFactory.Json, Ct);
        using var foreign = await boris.PostAsJsonAsync(Batches, AnnaBatch("Stolen"), CoreApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
    }

    [Fact]
    public async Task US03_OtherUsersBatchAndRecord_Return404()
    {
        using var anna = fixture.CreateClientAs(Seed.Anna);
        using var boris = fixture.CreateClientAs(Seed.Boris);
        var batch = await (await anna.PostAsJsonAsync(Batches, AnnaBatch("Private", 1), CoreApiFactory.Json, Ct)).ReadAsync<BatchDto>();
        var stage = batch.Items[0].Stages[0].Id;

        foreach (var (method, url) in new[]
        {
            ("GET", $"{Batches}/{batch.Id}"),
            ("POST", $"{Batches}/{batch.Id}/cancel"),
            ("POST", $"{Batches}/{batch.Id}/complete"),
            ("GET", $"{Batches}/{batch.Id}/kneading-plan"),
            ("POST", $"{Batches}/{batch.Id}/stages/{stage}/reset"),
        })
        {
            using var response = await boris.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var start = await boris.PostAsJsonAsync($"{Batches}/{batch.Id}/stages/{stage}/start", new StageActionRequest(), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.NotFound, start.StatusCode);
        var calendar = await (await boris.GetAsync($"{Batches}?pageSize=100", Ct)).ReadAsync<PagedResult<BatchSummaryDto>>();
        Assert.DoesNotContain(calendar.Items, b => b.Id == batch.Id);
    }

    [Fact]
    public async Task US27_US28_US30_StarterAndFeedingSchedule()
    {
        using var client = await fixture.Api.CreateAuthenticatedClientAsync(await fixture.Api.RegisterAsync());

        using var created = await client.PostAsJsonAsync("/api/v1/starters",
            new StarterRequest("Rye mother", 100, FeedingMode.Regular, 24, RiseHours: 12), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var starter = await created.ReadAsync<StarterDto>();

        var fedAt = new DateTimeOffset(2030, 1, 10, 8, 0, 0, TimeSpan.Zero);
        using var fed = await client.PostAsJsonAsync($"/api/v1/starters/{starter.Id}/feedings",
            new FeedingRequest(fedAt, 50, 50, 20, 24), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Created, fed.StatusCode);
        var feeding = await fed.ReadAsync<FeedingDto>();

        Assert.Equal(fedAt.AddHours(24), feeding.NextFeedingAt);
        Assert.Equal(fedAt.AddHours(12), feeding.ExpectedPeakAt);
        var reloaded = await (await client.GetAsync($"/api/v1/starters/{starter.Id}", Ct)).ReadAsync<StarterDto>();
        Assert.Equal(fedAt, reloaded.LastFedAt);
        var log = await (await client.GetAsync($"/api/v1/starters/{starter.Id}/feedings", Ct)).ReadAsync<PagedResult<FeedingDto>>();
        Assert.Single(log.Items);

        using var duplicate = await client.PostAsJsonAsync("/api/v1/starters",
            new StarterRequest("Rye mother", 100, FeedingMode.Regular, 24, RiseHours: 12), CoreApiFactory.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var delete = await client.DeleteAsync($"/api/v1/starters/{starter.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    private static async Task<string> WaitForMessageAsync(IChannel channel, string queue)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var result = await channel.BasicGetAsync(queue, autoAck: true, Ct);
            if (result is not null)
            {
                return Encoding.UTF8.GetString(result.Body.Span);
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException("No message was published.");
    }
}
