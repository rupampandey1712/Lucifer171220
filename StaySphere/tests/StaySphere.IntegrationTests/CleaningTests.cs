using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Hosting;
using StaySphere.Contracts;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Hosting;
using StaySphere.Contracts.Payments;
using StaySphere.Domain.Catalog;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class CleaningTests(ApiFactory api)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static async Task<Guid> BookAsync(HttpClient guest, Guid propertyId, DateOnly checkIn, int nights, int guests = 2)
    {
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(checkIn, checkIn.AddDays(nights), guests, null)))
            .ReadAsync<QuoteDto>();
        quote.Available.ShouldBeTrue();
        var reservation = await (await guest.PostJsonAsync("/api/v1/reservations",
            new CreateReservationRequest(propertyId, checkIn, checkIn.AddDays(nights), guests, quote.QuoteToken, null), Guid.NewGuid().ToString()))
            .ReadAsync<ReservationDto>();
        var pay = await guest.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString());
        (await pay.ReadAsync<PaymentDto>()).ReservationStatus.ShouldBe("Confirmed");
        return reservation.Id;
    }

    private static async Task<TurnoverScheduleDto> ScheduleAsync(HttpClient host, Guid propertyId) =>
        await (await host.GetAsync($"/api/v1/host/cleaning/turnovers?propertyId={propertyId}")).ReadAsync<TurnoverScheduleDto>();

    private static string Token(CleanerDto cleaner) => cleaner.Link["/cleaning/".Length..];

    [Fact]
    public async Task Turnovers_follow_bookings_and_cleaners_work_them_from_their_private_link()
    {
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id, maxGuests: 6);
        var (guestA, _) = await api.RegisterAsync("Ana Guest");
        var (guestB, _) = await api.RegisterAsync();
        var anon = api.CreateClient();

        var added = await host.PostJsonAsync("/api/v1/host/cleaning/cleaners", new SaveCleanerRequest("Maria Lopes", "maria@example.com", "+351 910 000 111"));
        added.StatusCode.ShouldBe(HttpStatusCode.OK);
        var maria = await added.ReadAsync<CleanerDto>();
        maria.Link.ShouldStartWith("/cleaning/");
        (await host.PostJsonAsync("/api/v1/host/cleaning/cleaners", new SaveCleanerRequest(" ", null, null))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var settings = await host.PutAsJsonAsync($"/api/v1/host/cleaning/settings/{propertyId}",
            new SaveCleaningSettingsRequest(maria.Id, 300, ["Fresh linen", "Bathroom"], 40m));
        settings.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await settings.ReadAsync<CleaningSettingsDto>()).Checklist.ShouldBe(["Fresh linen", "Bathroom"]);

        // Ana stays tonight; Bea arrives the day Ana leaves (a same-day turnaround) for two nights.
        await BookAsync(guestA, propertyId, Today, 1);
        var bea = await BookAsync(guestB, propertyId, Today.AddDays(1), 2, guests: 4);

        var schedule = await ScheduleAsync(host, propertyId);
        schedule.Turnovers.Select(t => t.Date).ShouldBe([Today.AddDays(1), Today.AddDays(3)]);
        var sameDay = schedule.Turnovers[0];
        sameDay.SameDay.ShouldBeTrue();
        sameDay.WindowMinutes.ShouldBe(240); // 11:00 → 15:00
        sameDay.Tight.ShouldBeTrue();        // the listing takes 5 hours to clean
        sameDay.NextGuests.ShouldBe(4);
        sameDay.GuestName.ShouldBe("Ana Guest");
        sameDay.Source.ShouldBe("StaySphere");
        sameDay.CleanerName.ShouldBe("Maria Lopes");
        sameDay.Pay.ShouldBe(40m);
        sameDay.Status.ShouldBe("Scheduled");
        schedule.Turnovers[1].SameDay.ShouldBeFalse();
        (schedule.Unassigned, schedule.Tight).ShouldBe((0, 1));

        // Maria's private page: no account, the address close to the day, the checklist.
        var page = await anon.GetAsync($"/api/v1/cleaning/{Token(maria)}");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var mine = await page.ReadAsync<CleanerScheduleDto>();
        mine.HostName.ShouldBe(hostAuth.User.DisplayName);
        mine.Jobs.Count.ShouldBe(2);
        mine.Jobs[0].Address.ShouldNotBeNullOrEmpty();
        mine.Jobs[0].Checklist.ShouldBe(["Fresh linen", "Bathroom"]);
        mine.Jobs[0].SameDay.ShouldBeTrue();
        (await anon.GetAsync("/api/v1/cleaning/not-a-real-link")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var job = mine.Jobs[0].Id;
        (await anon.PostJsonAsync($"/api/v1/cleaning/{Token(maria)}/jobs/{mine.Jobs[1].Id}/complete", new TurnoverNoteRequest(null)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // two days early
        (await (await anon.PostAsync($"/api/v1/cleaning/{Token(maria)}/jobs/{job}/start", null)).ReadAsync<CleanerJobDto>()).Status.ShouldBe("Started");
        (await anon.PostJsonAsync($"/api/v1/cleaning/{Token(maria)}/jobs/{job}/issue", new TurnoverNoteRequest("The kettle is broken")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var done = await (await anon.PostJsonAsync($"/api/v1/cleaning/{Token(maria)}/jobs/{job}/complete", new TurnoverNoteRequest("All set, new kettle needed")))
            .ReadAsync<CleanerJobDto>();
        done.Status.ShouldBe("Done");
        done.Address.ShouldBeNull(); // finished: no reason to keep showing it

        var notices = (await (await host.GetAsync("/api/v1/notifications?pageSize=50")).ReadAsync<PagedResult<NotificationDto>>()).Items;
        notices.ShouldContain(n => n.Type == "cleaning.issue" && n.Body.Contains("kettle is broken"));
        notices.ShouldContain(n => n.Type == "cleaning.done" && n.Body.Contains("Maria Lopes"));

        schedule = await ScheduleAsync(host, propertyId);
        var finished = schedule.Turnovers[0];
        (finished.Status, finished.CompletedBy, finished.IssueNote).ShouldBe(("Done", "cleaner", "The kettle is broken"));
        schedule.PayThisMonth.ShouldHaveSingleItem().ShouldBe(new CleanerPayDto(maria.Id, "Maria Lopes", 1, 40m, "EUR"));

        var ics = await (await anon.GetAsync($"/api/v1/cleaning/{Token(maria)}/calendar.ics")).Content.ReadAsStringAsync();
        ics.Split("BEGIN:VEVENT").Length.ShouldBe(2); // only the open job
        ics.ShouldContain($"DTSTART;VALUE=DATE:{Today.AddDays(3):yyyyMMdd}");

        // Bea cancels: her checkout cleaning is called off and the finished one no longer expects next guests.
        (await guestB.PostJsonAsync($"/api/v1/reservations/{bea}/cancel", new CancelReservationRequest("Plans changed"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        schedule = await HttpExtensions.EventuallyAsync(() => ScheduleAsync(host, propertyId), s => s.Turnovers.Count == 1);
        schedule.Turnovers[0].Status.ShouldBe("Done");
        (await (await anon.GetAsync($"/api/v1/cleaning/{Token(maria)}")).ReadAsync<CleanerScheduleDto>()).Jobs.Count.ShouldBe(1);

        // A new link retires the old one; removing Maria retires hers altogether.
        var rotated = await (await host.PostAsync($"/api/v1/host/cleaning/cleaners/{maria.Id}/link/rotate", null)).ReadAsync<CleanerDto>();
        (await anon.GetAsync($"/api/v1/cleaning/{Token(maria)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anon.GetAsync($"/api/v1/cleaning/{Token(rotated)}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.DeleteAsync($"/api/v1/host/cleaning/cleaners/{maria.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await anon.GetAsync($"/api/v1/cleaning/{Token(rotated)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var all = await (await host.GetAsync("/api/v1/host/cleaning/settings")).ReadAsync<IReadOnlyList<CleaningSettingsDto>>();
        all.Single(s => s.PropertyId == propertyId).DefaultCleanerId.ShouldBeNull();
    }

    [Fact]
    public async Task Hosts_only_see_and_change_their_own_cleaning()
    {
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id);
        var (other, _) = await api.RegisterHostAsync();
        var (guest, _) = await api.RegisterAsync();
        await BookAsync(guest, propertyId, Today.AddDays(5), 2);

        var turnover = (await ScheduleAsync(host, propertyId)).Turnovers.Single();
        turnover.CleanerId.ShouldBeNull();
        var mine = await (await host.PostJsonAsync("/api/v1/host/cleaning/cleaners", new SaveCleanerRequest("Tom", null, null))).ReadAsync<CleanerDto>();
        var theirs = await (await other.PostJsonAsync("/api/v1/host/cleaning/cleaners", new SaveCleanerRequest("Zed", null, null))).ReadAsync<CleanerDto>();

        (await other.GetAsync($"/api/v1/host/cleaning/turnovers?propertyId={propertyId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.PutAsJsonAsync($"/api/v1/host/cleaning/turnovers/{turnover.Id}", new UpdateTurnoverRequest(theirs.Id, null)))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.PutAsJsonAsync($"/api/v1/host/cleaning/settings/{propertyId}", new SaveCleaningSettingsRequest(null, 120, null, null)))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.DeleteAsync($"/api/v1/host/cleaning/cleaners/{mine.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await host.PutAsJsonAsync($"/api/v1/host/cleaning/turnovers/{turnover.Id}", new UpdateTurnoverRequest(theirs.Id, null)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await host.GetAsync("/api/v1/host/cleaning/turnovers?from=2030-01-01&to=2030-12-31")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await other.GetAsync($"/api/v1/cleaning/{Token(mine)}")).StatusCode.ShouldBe(HttpStatusCode.OK); // the link is the credential

        var assigned = await (await host.PutAsJsonAsync($"/api/v1/host/cleaning/turnovers/{turnover.Id}", new UpdateTurnoverRequest(mine.Id, "Key in the lockbox")))
            .ReadAsync<TurnoverDto>();
        (assigned.CleanerName, assigned.HostNote).ShouldBe(("Tom", "Key in the lockbox"));
        (await host.PostJsonAsync($"/api/v1/host/cleaning/turnovers/{turnover.Id}/complete", new TurnoverNoteRequest(null)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // a week early
        (await api.CreateClient().GetAsync("/api/v1/host/cleaning/turnovers")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private sealed class CapturingEmail : IEmailSender
    {
        public readonly List<EmailMessage> Sent = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            lock (Sent) Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_planner_includes_stays_imported_from_other_calendars_and_emails_cleaners_once()
    {
        var email = new CapturingEmail();
        using var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(email)));
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id);
        var cleaner = await (await host.PostJsonAsync("/api/v1/host/cleaning/cleaners", new SaveCleanerRequest("Ivy Clean", "ivy@example.com", null)))
            .ReadAsync<CleanerDto>();
        (await host.PutAsJsonAsync($"/api/v1/host/cleaning/settings/{propertyId}", new SaveCleaningSettingsRequest(cleaner.Id, 180, null, 30m)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A guest from another site stays nights today+1 … today+3 (checkout today+4), then one leaving tomorrow.
        Guid calendarId = default;
        await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var import = CalendarImport.Create(propertyId, "Airbnb", "www.airbnb.com", "cipher", DateTimeOffset.UtcNow).Value;
            db.CalendarImports.Add(import);
            var property = await db.Properties.Include(p => p.BlockedDates).FirstAsync(p => p.Id == propertyId);
            property.SyncImportedNights(import.Id, new HashSet<DateOnly> { Today, Today.AddDays(2), Today.AddDays(3), Today.AddDays(4) });
            await db.SaveChangesAsync();
            calendarId = import.Id;
        });

        async Task<int> RunAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ITurnoverPlanner>().RunAsync(CancellationToken.None);
        }

        await RunAsync();
        var schedule = await ScheduleAsync(host, propertyId);
        schedule.Turnovers.Select(t => (t.Date, t.Source)).ShouldBe([(Today.AddDays(1), "Airbnb"), (Today.AddDays(5), "Airbnb")]);
        schedule.Turnovers[0].NextCheckIn.ShouldBe(Today.AddDays(2));
        schedule.Turnovers.ShouldAllBe(t => t.CleanerName == "Ivy Clean" && t.Pay == 30m && t.GuestName == null);

        var toIvy = email.Sent.Where(m => m.To == "ivy@example.com").ToList();
        toIvy.Count.ShouldBe(1); // one email for both new jobs (the one tomorrow needs no separate reminder)
        toIvy[0].Subject.ShouldContain("2 new cleaning jobs");
        toIvy[0].HtmlBody.ShouldContain($"/cleaning/{Token(cleaner)}");

        await RunAsync();
        email.Sent.Count(m => m.To == "ivy@example.com").ShouldBe(1); // nothing new: no more emails

        // The other site cancels the later stay: its cleaning is called off on the next run.
        await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var property = await db.Properties.Include(p => p.BlockedDates).FirstAsync(p => p.Id == propertyId);
            property.SyncImportedNights(calendarId, new HashSet<DateOnly> { Today });
            await db.SaveChangesAsync();
        });
        await RunAsync();
        (await ScheduleAsync(host, propertyId)).Turnovers.Select(t => t.Date).ShouldBe([Today.AddDays(1)]);
    }
}
