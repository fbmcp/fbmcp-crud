// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Net;
using System.Net.Http.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Ai;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Fbmcp.Crud.RealEstate.Tests;

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class ReviewTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private readonly ChannelApi _api = new(false, ("Reviews", "true"), ("ReviewAi:SortUrl", "http://sort.test"), ("ReviewAi:ReplyUrl", "http://reply.test"), ("ReviewAi:Key", "a-key"));
    private HttpClient _c = null!;

    private StandInChannex Channex => _api.Channex;
    private StandInModel Model => _api.Model;
    private DateTimeOffset Now => _api.Time.Now;

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _c = _api.As("host");
    }

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    /// <summary>A house that a platform sells.</summary>
    private async Task<(Guid Id, string Property)> Linked(string name = "Seaside flat", HttpClient? owner = null)
    {
        HttpClient c = owner ?? _c;
        HouseDto h = await (await c.Post("/api/v1/houses", new HouseInput(
            name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
            City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens",
            ContactEmail: "host@example.test", ContactPhone: "+30 210 0000000"))).Read<HouseDto>();
        await (await c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).Read<ChannelStatusDto>();
        await _api.Round();
        string property = "";
        await _api.Do<RealEstateDbContext>(async db => property = (await db.Channels.FirstAsync(x => x.HouseId == h.Id)).PropertyId!);
        Channex.Link("AirBNB", active: true, "Payout Amount", property);
        await _api.Round();
        return (h.Id, property);
    }

    private Task Read() => _api.Do<ChannelReviews>(r => r.RunAsync(CancellationToken.None));

    /// <summary>Reads only each house's own reviews. With many houses, the newest reviews of all do not reach back to old ones.</summary>
    private async Task ReadHouses()
    {
        DateTimeOffset never = Now.AddYears(1);
        await _api.Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, never)));
        await Read();
    }

    /// <summary>Reads again now, whatever the clock says.</summary>
    private async Task ReadAgain()
    {
        await _api.Do<RealEstateDbContext>(async db =>
        {
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, (DateTimeOffset?)null));
            await db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, (DateTimeOffset?)null));
        });
        await Read();
    }

    /// <summary>Lets the model work until nothing is left.</summary>
    private async Task<int> Think()
    {
        int n = 0;
        bool more = true;
        while (more)
        {
            await _api.Do<ReviewWork>(async w => more = await w.AnyAsync());
            n += more ? 1 : 0;
            Assert.True(n < 500, "It works for ever.");
        }
        return n;
    }

    private async Task<IReadOnlyList<ReviewDto>> List(string query = "", HttpClient? c = null) => await (await (c ?? _c).GetAsync("/api/v1/reviews" + query)).Items<ReviewDto>();

    private async Task<ReviewDto> One(string id) => (await List()).Single(r => r.Id == id);

    private async Task<ReviewSummary> Summary(string query = "") => await (await _c.GetAsync("/api/v1/reviews/summary" + query)).Read<ReviewSummary>();

    private static (string, bool, (string, bool, string)[]) Says(string topic, bool good, string quote, bool urgent = false) => ("en", urgent, [(topic, good, quote)]);

    [Fact]
    public async Task Reviews_arrive_at_their_house_and_only_its_owner_sees_them()
    {
        (Guid a, string pa) = await Linked("Flat A");
        (Guid b, string pb) = await Linked("Flat B");
        (_, string other) = await Linked("Not mine", _api.As("else"));
        Channex.Sell(pa, "stay-1", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 5));
        await _api.Read();
        Channex.Review(pa, "Lovely.", Now.AddDays(-1), booking: "stay-1");
        Channex.Review(pb, null, Now.AddDays(-2), "BookingCom", 7.5);
        string theirs = Channex.Review(other, "Secret.", Now.AddDays(-1));
        await Read();

        IReadOnlyList<ReviewDto> mine = await List();
        Assert.Equal([a, b], mine.Select(r => r.HouseId));
        Assert.Equal(("Airbnb", "Lovely.", 8m, new DateOnly(2026, 3, 1)), (mine[0].Platform, mine[0].Text, mine[0].Score, mine[0].CheckIn));
        Assert.Equal(6m, mine[0].Scores["cleanliness"]);
        Assert.Equal(("Booking.com", null, 7.5m, true), (mine[1].Platform, mine[1].Text, mine[1].Score, mine[1].Sorted));
        Assert.Single(await List("", _api.As("else")));

        // Another owner's review does not exist for this one, whatever they try.
        foreach (Func<Task<HttpResponseMessage>> call in (Func<Task<HttpResponseMessage>>[])
        [
            () => _c.Put($"/api/v1/reviews/{theirs}/topics", new ReviewTopicsInput([])),
            () => _c.PostAsync($"/api/v1/reviews/{theirs}/seen", null),
            () => _c.Put($"/api/v1/reviews/{theirs}/reply", new ReviewReplyInput("Hi")),
            () => _c.DeleteAsync($"/api/v1/reviews/{theirs}/reply"),
            () => _c.Post($"/api/v1/reviews/{theirs}/reply", new ReviewReplyInput("Hi")),
        ])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await call()).StatusCode);
        }
        Assert.Empty(Channex.Replies);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("else").GetAsync($"/api/v1/reviews?houseId={a}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("else").GetAsync($"/api/v1/reviews/summary?houseId={a}")).StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Reviews_that_fail_never_hold_back_a_sold_night(HttpStatusCode status)
    {
        (Guid house, string property) = await Linked();
        Channex.Fail = call => call.Contains("reviews", StringComparison.Ordinal) || call.Contains("applications", StringComparison.Ordinal) ? StandInChannex.Answer(status) : null;
        for (int i = 0; i < 10; i++)
        {
            await ReadAgain();
            _api.Time.Now += TimeSpan.FromSeconds(1);
        }

        await _c.Post($"/api/v1/houses/{house}/bookings", new BookingInput("Ada", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 3), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null));
        await _api.Send();
        Assert.Equal(0, Channex.Free[(property, new DateOnly(2026, 4, 1))]);

        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromHours(2);
        Channex.Review(property, "Back again.", Now);
        await ReadAgain();
        Assert.Single(await List());
    }

    [Fact]
    public async Task A_hidden_review_is_kept_without_its_words_until_the_platform_opens_it()
    {
        (_, string p) = await Linked();
        string id = Channex.Review(p, "Filthy.", Now, change: a => a["is_hidden"] = true);
        await Read();
        Assert.Equal(0, await Think());
        ReviewDto hidden = await One(id);
        Assert.True(hidden is { Hidden: true, Text: null, Score: null, GuestName: null, Scores.Count: 0, Reply.CanPost: false });
        Assert.Equal(0, (await Summary()).Count);

        Channex.Reviews[id]["attributes"]!["is_hidden"] = false;
        await ReadAgain();
        await Think();
        Assert.Equal("Filthy.", (await One(id)).Text);
        Assert.Equal(ReplyState.Ready, (await One(id)).Reply.State);
    }

    [Fact]
    public async Task An_announcement_brings_a_new_review_at_once_and_a_change_of_an_old_one()
    {
        (_, string p) = await Linked();
        string old = Channex.Review(p, "Fine.", Now.AddDays(-200));
        await Read();
        // The first round read the house, the second the newest of all.
        await Read();
        Channex.Review(p, "New.", Now);
        await Read();
        Assert.Equal(["Fine."], (await List()).Select(r => r.Text));

        HttpClient channex = _api.CreateClient();
        channex.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
        channex.DefaultRequestHeaders.Add(ChannelEndpoints.SecretHeader, ChannelApi.Secret);
        await channex.PostAsJsonAsync("/api/v1/channel-events", new { @event = "review", property_id = p });
        await Read();
        Assert.Equal(["New.", "Fine."], (await List()).Select(r => r.Text));
        Channex.Reviews[old]["attributes"]!["content"] = "Fine, but noisy.";
        await Read();
        Assert.Equal(["New.", "Fine."], (await List()).Select(r => r.Text));
        await channex.PostAsJsonAsync("/api/v1/channel-events", new { @event = "updated_review", property_id = p });
        await Read();
        Assert.Equal(["New.", "Fine, but noisy."], (await List()).Select(r => r.Text));
    }

    [Fact]
    public async Task Reviews_stay_when_Channex_no_longer_lists_them()
    {
        (_, string p) = await Linked();
        Model.Sort = _ => ("en", false, [("wifi", false, "Slow wifi")]);
        string id = Channex.Review(p, "Slow wifi.", Now.AddDays(-5));
        await Read();
        await Think();
        ReviewDto before = await One(id);
        Assert.Single(before.Topics);

        // Its posting is not certain when the review goes from the list.
        Channex.Fail = c => c.EndsWith("/reply", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.GatewayTimeout) : null;
        await (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).Read<ReviewDto>();
        Channex.Fail = null;
        Channex.Reviews.Clear();
        await ReadAgain();
        Assert.Equal(ReplyState.Sending, (await One(id)).Reply.State);
        _api.Time.Now += TimeSpan.FromMinutes(62);
        await ReadHouses();
        ReviewDto after = await One(id);
        Assert.Equal((before.Text, before.Score, ReplyState.Ready, "Thanks"), (after.Text, after.Score, after.Reply.State, after.Reply.Text));
        Assert.Equal(before.Topics, after.Topics);

        // Another account of the house brings its own and takes nothing away.
        Channex.Accounts.Clear();
        Channex.Link("BookingCom", active: true, null, p);
        string other = Channex.Review(p, "Nice.", Now.AddDays(-200), "BookingCom");
        await _api.Round();
        await ReadHouses();
        Assert.Equal(new[] { id, other }.Order(), (await List()).Select(r => r.Id).Order());
        // Unlinked altogether: both are still there.
        Channex.Accounts.Clear();
        await _api.Round();
        await ReadAgain();
        Assert.Equal(2, (await List()).Count);
    }

    [Fact]
    public async Task Every_review_is_read_however_many_there_are()
    {
        (_, string p) = await Linked();
        for (int i = 0; i < 250; i++)
        {
            Channex.Review(p, $"Review {i}", Now.AddHours(-i));
        }
        await Read();
        PageOf<ReviewDto> page = await (await _c.GetAsync("/api/v1/reviews?pageSize=50&page=5")).Read<PageOf<ReviewDto>>();
        Assert.Equal((250, 50, "Review 249"), (page.Total, page.Items.Count, page.Items[^1].Text));
    }

    [Fact]
    public async Task A_subject_counts_only_with_the_guests_own_words()
    {
        (_, string p) = await Linked();
        Model.Sort = _ => ("en", false, [("wifi", false, "WIFI   kept dropping"), ("noise", false, "loud neighbours"), ("Pool", true, "pool")]);
        string id = Channex.Review(p, "The wifi kept dropping. Nice pool!", Now);
        await Read();
        await Think();
        Assert.Equal([("wifi", false), ("pool", true)], (await One(id)).Topics.Select(t => (t.Topic, t.Good)));

        // The owner's own subject is offered for the next review.
        Channex.Review(p, "Great pool", Now);
        await ReadAgain();
        Model.Sort = _ => Says("pool", true, "pool");
        await Think();
        Assert.Equal(2, (await Summary()).Topics.Single(t => t.Topic == "pool").Praise);
    }

    [Theory]
    [InlineData(0, 2, ReviewLabel.GoesWrong)]
    [InlineData(20, 3, ReviewLabel.KeepsComingUp)]
    [InlineData(3, 0, ReviewLabel.GoesWell)]
    [InlineData(4, 1, ReviewLabel.GoesWell)]
    [InlineData(3, 1, ReviewLabel.GoesWrong)]
    [InlineData(2, 0, ReviewLabel.None)]
    public void Labels_follow_the_counts(int praise, int complaints, ReviewLabel label) => Assert.Equal(label, ReviewTopics.Label(praise, complaints));

    [Fact]
    public async Task What_keeps_coming_up_shows_its_reviews_and_starts_again_after_the_repair()
    {
        (Guid house, string p) = await Linked();
        Model.Sort = t => Says("wifi", t.StartsWith("Good", StringComparison.Ordinal), "wifi");
        for (int i = 1; i <= 3; i++)
        {
            Channex.Review(p, $"Bad wifi {i}", Now.AddDays(-10 * i));
        }
        Channex.Review(p, "Good wifi", Now.AddDays(-5));
        Channex.Review(p, "Bad wifi long ago", Now.AddDays(-400));
        await Read();
        await Think();

        ReviewSummary s = await Summary();
        ReviewTopicCountDto wifi = Assert.Single(s.Problems);
        Assert.Equal((house, "wifi", 1, 3, ReviewLabel.KeepsComingUp, false), (wifi.HouseId, wifi.Topic, wifi.Praise, wifi.Complaints, wifi.Label, wifi.HasTask));
        Assert.Equal((4, 0), (s.Count, s.Unsorted));
        Assert.Equal(3, (await List($"?houseId={house}&topic=wifi&good=false")).Count);
        Assert.Equal(["wifi"], (await Figures(house)).ReviewProblems);

        // A task for it: Home is quiet. Done: what was written before no longer counts.
        MaintenanceInput task = new("New router", MaintenanceCategory.Repair, MaintenancePriority.Normal, new DateOnly(2026, 3, 20), MaintenanceStatus.Planned, null, null, null, null, Recurrence.None, null, "Wifi");
        MaintenanceDto made = (await (await _c.Post($"/api/v1/houses/{house}/maintenance", task)).Read<MaintenanceSaved>()).Task;
        Assert.Empty((await Figures(house)).ReviewProblems);
        Assert.True((await Summary($"?houseId={house}")).Problems.Single().HasTask);
        // A form that does not know the subject leaves it on.
        await (await _c.Put($"/api/v1/houses/{house}/maintenance/{made.Id}", task with { Status = MaintenanceStatus.Done, CompletedOn = new DateOnly(2026, 3, 10), ReviewTopic = null })).Read<MaintenanceSaved>();
        Assert.Empty((await Summary()).Problems);
        Assert.Equal((1, 0), ((await Summary()).Topics.Single().Praise, (await Summary()).Topics.Single().Complaints));
        // The list behind a figure has what the figure counts.
        Assert.Empty(await List($"?houseId={house}&topic=wifi&good=false"));

        Channex.Review(p, "Bad wifi still", Now);
        await ReadAgain();
        await Think();
        Assert.Equal(1, (await Summary()).Topics.Single().Complaints);
        Assert.Single(await List($"?houseId={house}&topic=wifi&good=false"));
    }

    private async Task<HouseFigures> Figures(Guid house) => (await (await _c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>()).Houses.Single(h => h.Id == house);

    [Fact]
    public async Task One_danger_is_enough_until_the_owner_dealt_with_it()
    {
        (Guid house, string p) = await Linked();
        // The model names the danger, but does not call it urgent.
        Model.Sort = _ => Says("safety", false, "did not lock");
        string id = Channex.Review(p, "The door did not lock.", Now.AddDays(-1));
        Channex.Review(p, "The door did not lock, last year.", Now.AddDays(-60));
        await Read();
        await Think();
        Assert.Equal([id], (await List("?urgent=true")).Select(r => r.Id));
        Assert.Equal((1, 1), ((await Figures(house)).UrgentReviews, (await Summary()).Urgent));
        Assert.Equal(HttpStatusCode.NoContent, (await _c.PostAsync($"/api/v1/reviews/{id}/seen", null)).StatusCode);
        Assert.Equal((0, false), ((await Figures(house)).UrgentReviews, (await One(id)).Urgent));
    }

    [Fact]
    public async Task An_admin_switches_the_models_off_and_on_again()
    {
        const string Choice = "/api/v1/ai/reviews";
        (_, string p) = await Linked();
        HttpClient admin = _api.As("boss", "admin");
        AiChoiceDto first = await (await admin.GetAsync(Choice)).Read<AiChoiceDto>();
        Assert.Equal((AiMode.Local, true, null), (first.Mode, first.Ready, first.UpdatedBy));

        AiChoiceDto off = await (await admin.Put(Choice, new { mode = "off" })).Read<AiChoiceDto>();
        Assert.Equal((AiMode.Off, "boss", Now), (off.Mode, off.UpdatedBy, off.UpdatedAt!.Value));
        string id = Channex.Review(p, "Lovely.", Now);
        await Read();
        Assert.Equal(0, await Think());
        Assert.Equal(0, (await Summary()).Unsorted);
        Assert.Equal(ReplyState.None, (await One(id)).Reply.State);

        // Nothing but these two, and an empty change is none.
        foreach (string wrong in (string[])["{\"mode\":\"cloud\"}", "{\"mode\":7}", "{\"mode\":null}", "{}"])
        {
            using var body = new StringContent(wrong, System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync(Choice, body)).StatusCode);
        }
        Assert.Equal(AiMode.Off, (await (await admin.GetAsync(Choice)).Read<AiChoiceDto>()).Mode);

        await (await admin.Put(Choice, new { mode = "local" })).Read<AiChoiceDto>();
        Assert.Equal(1, (await Summary()).Unsorted);
        Assert.True(await Think() > 0);
    }

    [Fact]
    public async Task What_the_owner_corrects_stays()
    {
        (_, string p) = await Linked();
        Model.Sort = _ => Says("wifi", false, "slow");
        string id = Channex.Review(p, "Everything was slow.", Now);
        await Read();
        await Think();
        ReviewDto r = await (await _c.Put($"/api/v1/reviews/{id}/topics", new ReviewTopicsInput([new("Hot  water", false)]))).Read<ReviewDto>();
        Assert.Equal([new ReviewTopicDto("hot water", false, null)], r.Topics);
        Channex.Reviews[id]["attributes"]!["content"] = "Everything was very slow.";
        await ReadAgain();
        await Think();
        Assert.Equal(["hot water"], (await One(id)).Topics.Select(t => t.Topic));
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Put($"/api/v1/reviews/{id}/topics", new ReviewTopicsInput([new("?", false)]))).StatusCode);
    }

    [Fact]
    public async Task A_new_review_gets_a_draft_by_itself_and_nothing_is_posted()
    {
        (Guid house, string p) = await Linked();
        Model.Sort = _ => ("el", false, []);
        Model.Reply = _ => "Ευχαριστούμε.";
        string id = Channex.Review(p, "Πολύ ωραίο.", Now);
        string old = Channex.Review(p, "Παλιό.", Now.AddDays(-40));
        string answered = Channex.Review(p, "Απαντημένο.", Now, change: a => a["is_replied"] = true);
        string late = Channex.Review(p, "Αργά.", Now.AddDays(-3), change: a => a["expired_at"] = "2026-03-14T00:00:00");
        string score = Channex.Review(p, null, Now, "BookingCom");
        await Read();
        await Think();
        Assert.Equal("a-key", Model.Key);

        ReviewReplyDto reply = (await One(id)).Reply;
        Assert.Equal((ReplyState.Ready, "Ευχαριστούμε.", "English: Ευχαριστούμε.", true), (reply.State, reply.Text, reply.English, reply.CanPost));
        Assert.Equal("English: Πολύ ωραίο.", (await One(id)).English);
        foreach (string none in (string[])[old, answered, late, score])
        {
            Assert.Null((await One(none)).Reply.Text);
        }
        Assert.Equal((1, 1), ((await Figures(house)).RepliesReady, (await Summary()).RepliesReady));
        Assert.Equal([id], (await List("?replyReady=true")).Select(r => r.Id));

        // Whatever runs by itself runs many times: only a person posts.
        for (int i = 0; i < 5; i++)
        {
            _api.Time.Now += TimeSpan.FromDays(1);
            await _api.Round();
            await ReadAgain();
            await Think();
        }
        Assert.Empty(Channex.Replies);
        foreach (string no in (string[])[late, score, answered])
        {
            Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{no}/reply", new ReviewReplyInput("Hello"))).StatusCode);
        }
        Assert.Empty(Channex.Replies);
    }

    [Fact]
    public async Task A_reply_that_the_platform_no_longer_takes_is_not_brought_up()
    {
        (Guid house, string p) = await Linked();
        string id = Channex.Review(p, "Nice.", Now, change: a => a["expired_at"] = Now.AddDays(2).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        await Read();
        await Think();
        Assert.Equal((1, 1, 1), ((await Figures(house)).RepliesReady, (await Summary()).RepliesReady, (await List("?replyReady=true")).Count));
        _api.Time.Now += TimeSpan.FromDays(3);
        Assert.Equal((0, 0, 0), ((await Figures(house)).RepliesReady, (await Summary()).RepliesReady, (await List("?replyReady=true")).Count));
        Assert.False((await One(id)).Reply.CanPost);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Late"))).StatusCode);
    }

    [Fact]
    public async Task Pressing_many_times_posts_the_approved_text_once()
    {
        (_, string p) = await Linked();
        string id = Channex.Review(p, "Nice.", Now);
        await Read();
        await Think();
        Channex.During = c => c.EndsWith("/reply", StringComparison.Ordinal) ? Task.Delay(200) : Task.CompletedTask;
        HttpResponseMessage[] pressed = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks, my words."))));
        Assert.Single(pressed, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal([(id, "Thanks, my words.")], Channex.Replies);
        Assert.Equal(ReplyState.Sent, (await One(id)).Reply.State);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Again"))).StatusCode);

        // Once the platform shows it, the text is not kept here; who approved it is.
        Channex.Reviews[id]["attributes"]!["is_replied"] = true;
        await ReadAgain();
        Assert.Equal((ReplyState.Posted, null), ((await One(id)).Reply.State, (await One(id)).Reply.Text));
        await _api.Do<RealEstateDbContext>(async db => Assert.Equal(("user-host", null), await db.Reviews.Select(r => new ValueTuple<string?, Sealed?>(r.ReplyBy, r.Reply)).SingleAsync()));
    }

    [Fact]
    public async Task A_reply_that_may_have_arrived_is_not_sent_again_before_the_platform_was_asked()
    {
        (_, string p) = await Linked();
        string id = Channex.Review(p, "Nice.", Now);
        await Read();
        await Think();
        Channex.Fail = c => c.EndsWith("/reply", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.InternalServerError) : null;
        Assert.Equal(ReplyState.Sending, (await (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).Read<ReviewDto>()).Reply.State);
        Channex.Fail = null;
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).StatusCode);
        _api.Time.Now += TimeSpan.FromMinutes(50);
        await ReadAgain();
        Assert.Equal(ReplyState.Sending, (await One(id)).Reply.State);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).StatusCode);
        _api.Time.Now += TimeSpan.FromMinutes(20);
        await ReadAgain();
        ReviewReplyDto back = (await One(id)).Reply;
        Assert.Equal((ReplyState.Ready, "Thanks"), (back.State, back.Text));
        Assert.Contains("Look at Airbnb first", back.Error, StringComparison.Ordinal);

        // Refused for certain: the text is kept and can go again at once.
        Channex.Fail = c => c.EndsWith("/reply", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).StatusCode);
        Assert.Equal((ReplyState.Ready, "Thanks"), ((await One(id)).Reply.State, (await One(id)).Reply.Text));
        Channex.Fail = null;
        await (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).Read<ReviewDto>();
        Assert.Single(Channex.Replies);
    }

    [Fact]
    public async Task A_reply_that_arrived_without_an_answer_is_found_by_itself_and_never_sent_twice()
    {
        (_, string p) = await Linked();
        // Older than what the regular reading of the newest looks at.
        string id = Channex.Review(p, "Nice.", Now.AddDays(-5));
        await Read();
        await Think();
        await Read();
        Channex.Fail = c => c.EndsWith("/reply", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.GatewayTimeout) : null;
        await (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput("Thanks"))).Read<ReviewDto>();
        Channex.Reviews[id]["attributes"]!["is_replied"] = true;
        _api.Time.Now += TimeSpan.FromMinutes(62);
        await Read();
        Assert.Equal((ReplyState.Posted, null, null), ((await One(id)).Reply.State, (await One(id)).Reply.Text, (await One(id)).Reply.Error));
        Assert.Equal(1, Channex.Calls.Count(c => c.EndsWith("/reply", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_approved_reply_goes_out_while_all_that_can_wait_has_to()
    {
        var api = new ChannelApi(false, ("Reviews", "true"), ("CallsPerMinute", "30"));
        await api.InitializeAsync();
        try
        {
            await api.Do<ChannelCalls>(async calls =>
            {
                await Assert.ThrowsAsync<ChannexException>(async () =>
                {
                    for (int i = 0; i < 30; i++)
                    {
                        await calls.TakeAsync(CallKind.OtherLater, CancellationToken.None);
                    }
                });
                await Assert.ThrowsAsync<ChannexException>(() => calls.TakeAsync(CallKind.Reviews, CancellationToken.None));
            });
            // Reading reviews is stopped too, because it failed.
            await api.Do<ChannelCalls>(calls => calls.FailedAsync(CallGroup.Reviews, new ChannexException("Slow.", retryAfter: TimeSpan.FromMinutes(5), status: HttpStatusCode.TooManyRequests)));
            await api.Do<ChannexClient>(c => c.ReplyAsync("r1", "Thanks", CancellationToken.None));
            Assert.Equal([("r1", "Thanks")], api.Channex.Replies);
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }

    [Fact]
    public async Task The_worker_does_it_without_being_asked()
    {
        var api = new ChannelApi(true, ("Reviews", "true"), ("ReviewAi:SortUrl", "http://sort.test"), ("ReviewAi:ReplyUrl", "http://reply.test"));
        await api.InitializeAsync();
        try
        {
            Guid house = Guid.CreateVersion7();
            await api.Do<RealEstateDbContext>(async db =>
            {
                DateTimeOffset now = api.Time.Now;
                db.Houses.Add(new House { Id = house, OwnerId = "user-host", Name = "Flat", Address = "", Postcode = "", Currency = "EUR", CreatedAt = now, UpdatedAt = now });
                db.Reviews.Add(new Review { Id = "r1", HouseId = house, Platform = "Airbnb", Text = "Nice.", WrittenAt = now, Scores = "{}" });
                await db.SaveChangesAsync();
            });
            IReadOnlyList<ReviewDto> all = [];
            for (int i = 0; i < 100 && (all.Count == 0 || all[0].Reply.State != ReplyState.Ready); i++)
            {
                await Task.Delay(200);
                all = await List("", api.As("host"));
            }
            Assert.Equal((true, ReplyState.Ready), (all[0].Sorted, all[0].Reply.State));
            Assert.Empty(api.Channex.Replies);
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }

    [Fact]
    public void Several_servers_share_the_work_and_each_has_its_own()
    {
        static ReviewAiOptions Read(string sort, string reply) => ReviewAiOptions.Read(new ConfigurationBuilder()
            .AddInMemoryCollection([new("ReviewAi:SortUrl", sort), new("ReviewAi:ReplyUrl", reply), new("ReviewAi:Key", " k ")]).Build());

        ReviewAiOptions o = Read("http://a.test:1, https://b.test/", "http://c.test");
        Assert.Equal([(new Uri("http://a.test:1/"), true), (new Uri("https://b.test/"), true), (new Uri("http://c.test/"), false)], o.Servers.Select(s => (s.Url, s.Sorts)));
        Assert.Equal("k", o.Key);
        Assert.False(Read("", "").Enabled);
        Assert.Throws<InvalidOperationException>(() => Read("http://a.test,b", ""));
        Assert.Throws<InvalidOperationException>(() => Read("", "http://c.test"));
    }

    [Fact]
    public async Task Old_reviews_that_Channex_fetches_late_are_read_an_hour_and_a_day_after_linking()
    {
        (_, string p) = await Linked();
        await ReadHouses();
        Assert.Empty(await List());

        string first = Channex.Review(p, "Nice.", Now.AddDays(-200));
        _api.Time.Now += TimeSpan.FromMinutes(50);
        await ReadHouses();
        Assert.Empty(await List());
        _api.Time.Now += TimeSpan.FromMinutes(11);
        await ReadHouses();
        Assert.Equal([first], (await List()).Select(r => r.Id));

        string second = Channex.Review(p, "Fine.", Now.AddDays(-300));
        _api.Time.Now += TimeSpan.FromHours(24);
        await ReadHouses();
        Assert.Equal([first, second], (await List()).Select(r => r.Id).Order());

        // From then on once in 30 days.
        string third = Channex.Review(p, "Good.", Now.AddDays(-250));
        _api.Time.Now += TimeSpan.FromDays(29);
        await ReadHouses();
        Assert.Equal(2, (await List()).Count);
        _api.Time.Now += TimeSpan.FromDays(2);
        await ReadHouses();
        Assert.Contains(third, (await List()).Select(r => r.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_second_account_of_a_house_gets_its_old_reviews_read_at_once(bool withImport)
    {
        (_, string p) = await Linked();
        _api.Time.Now += TimeSpan.FromDays(3);
        await ReadHouses();
        string old = Channex.Review(p, "Nice.", Now.AddDays(-200), "BookingCom");
        await ReadHouses();
        Assert.Empty(await List());
        string account = Channex.Link("BookingCom", active: true, null, p);
        if (!withImport)
        {
            Channex.Accounts[account]["attributes"]!["actions"] = new System.Text.Json.Nodes.JsonArray();
        }
        await _api.Round();
        await ReadHouses();
        Assert.Equal([old], (await List()).Select(r => r.Id));
    }

    [Fact]
    public async Task A_changed_review_gets_a_new_draft_but_the_owners_text_stays()
    {
        (_, string p) = await Linked();
        Model.Reply = t => "About: " + t;
        string a = Channex.Review(p, "One", Now), b = Channex.Review(p, "Two", Now);
        await Read();
        await Think();
        ReviewDto edited = await (await _c.Put($"/api/v1/reviews/{b}/reply", new ReviewReplyInput("Mine"))).Read<ReviewDto>();
        Assert.True(edited.Reply is { State: ReplyState.Ready, Edited: true, Outdated: false, English: null });
        foreach (string id in (string[])[a, b])
        {
            Channex.Reviews[id]["attributes"]!["content"] = "Changed";
        }
        await ReadAgain();
        await Think();
        Assert.Equal(("About: Changed", false), ((await One(a)).Reply.Text, (await One(a)).Reply.Outdated));
        Assert.Equal(("Mine", true), ((await One(b)).Reply.Text, (await One(b)).Reply.Outdated));

        // Thrown away: no new one comes. Answered at the platform: the draft goes.
        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync($"/api/v1/reviews/{b}/reply")).StatusCode);
        Channex.Reviews[a]["attributes"]!["is_replied"] = true;
        await ReadAgain();
        await Think();
        Assert.Equal((ReplyState.Discarded, null), ((await One(b)).Reply.State, (await One(b)).Reply.Text));
        Assert.Equal((ReplyState.Posted, null), ((await One(a)).Reply.State, (await One(a)).Reply.Text));
    }

    [Theory]
    [InlineData("Call me at +30 694 123 4567")]
    [InlineData("Write to host@example.test")]
    [InlineData("See https://example.test")]
    public async Task A_reply_with_contact_details_is_neither_drafted_nor_posted(string text)
    {
        (_, string p) = await Linked();
        Model.Reply = _ => text;
        string id = Channex.Review(p, "Nice.", Now);
        await Read();
        await Think();
        Assert.Equal(ReplyState.None, (await One(id)).Reply.State);
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Post($"/api/v1/reviews/{id}/reply", new ReviewReplyInput(text))).StatusCode);
        Assert.Empty(Channex.Replies);
    }

    [Fact]
    public void Numbers_that_are_no_phone_number_may_be_in_a_reply() =>
        Assert.False(ReviewModel.Contact("You stayed 3 nights in 2026, from 1 to 4 March, and gave us 9.5 out of 10."));

    [Fact]
    public async Task While_the_model_is_down_reviews_show_and_their_work_waits()
    {
        (_, string p) = await Linked();
        string id = Channex.Review(p, "Nice.", Now);
        await Read();
        Model.Fail = _ => StandInChannex.Answer(HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<ModelDownException>(Think);
        Assert.Equal((false, 1), ((await One(id)).Sorted, (await Summary()).Unsorted));
        Model.Fail = null;
        await Think();
        Assert.Equal((true, ReplyState.Ready), ((await One(id)).Sorted, (await One(id)).Reply.State));

        // A useless answer is tried a few times, further and further apart, and the others go on.
        Model.Asked.Clear();
        string bad = Channex.Review(p, "Broken.", Now);
        Model.Fail = _ => StandInChannex.Answer(HttpStatusCode.OK, "nonsense");
        await ReadAgain();
        for (int i = 0; i < 12; i++)
        {
            await Think();
            _api.Time.Now += TimeSpan.FromHours(6);
        }
        Assert.Equal(ReviewWork.MaxAttempts, Model.Asked.Count);
        // It is given up, so nobody is told that it is still being worked on.
        Assert.Equal((false, 0), ((await One(bad)).Sorted, (await Summary()).Unsorted));
    }

    [Fact]
    public async Task Several_workers_never_do_the_same_review_and_a_late_answer_for_an_old_text_is_dropped()
    {
        (_, string p) = await Linked();
        for (int i = 0; i < 12; i++)
        {
            Channex.Review(p, $"Number {i}", Now.AddMinutes(-i));
        }
        await Read();
        Model.During = _ => Task.Delay(20);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Think()));
        Assert.Equal(12, Model.Asked.Count(a => a.Kind == "sort"));
        Assert.Equal(12, Model.Asked.Count(a => a.Kind == "reply"));

        string id = Channex.Review(p, "Before", Now);
        await ReadAgain();
        Model.Sort = t => Says(t == "Before" ? "wifi" : "noise", false, t);
        bool once = false;
        Model.During = async kind =>
        {
            if (kind == "sort" && !once)
            {
                once = true;
                Channex.Reviews[id]["attributes"]!["content"] = "After";
                await ReadAgain();
            }
        };
        await Think();
        Assert.Equal(["noise"], (await One(id)).Topics.Select(t => t.Topic));
    }

    [Fact]
    public async Task Without_the_setting_nothing_is_asked_or_switched_on()
    {
        var api = new ChannelApi();
        await api.InitializeAsync();
        try
        {
            await api.Do<ChannelReviews>(r => r.RunAsync(CancellationToken.None));
            Assert.DoesNotContain(api.Channex.Calls, c => c.Contains("reviews", StringComparison.Ordinal) || c.Contains("applications", StringComparison.Ordinal));
            Assert.False((await (await api.As("host").GetAsync("/api/v1/reviews/summary")).Read<ReviewSummary>()).Available);
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }
}
