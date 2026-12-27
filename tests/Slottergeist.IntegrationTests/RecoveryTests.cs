using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Slottergeist.Domain;
using Slottergeist.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace Slottergeist.IntegrationTests;

// Dedicated database, no live worker. Each call resolves a fresh service and
// DbContext so recovery cannot depend on process-local timers or cached rows.
public sealed class RecoveryTests(PlatformFixture fx) : IClassFixture<PlatformFixture>, IAsyncLifetime
{
    sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    readonly TestClock clock = new();
    Guid company;
    string url = "";
    readonly Guid booking = Guid.NewGuid();

    async Task<T> WithDb<T>(Func<RentalDb, Task<T>> work)
    {
        await using var scope = fx.App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<RentalDb>());
    }

    public async Task InitializeAsync()
    {
        var integration = await WithDb(db => db.Integrations.SingleAsync());
        company = integration.CompanyId;
        url = integration.Url;
        fx.Receiver.Code = HttpStatusCode.OK;
    }

    public async Task DisposeAsync()
    {
        fx.Receiver.BeforeReply = null;
        fx.Receiver.RetryAfter = null;
        await WithDb(async db =>
        {
            await db.Outbox.ExecuteDeleteAsync();
            return await db.Integrations.ExecuteUpdateAsync(x => x.SetProperty(i => i.RecoveryEventId, (Guid?)null)
                .SetProperty(i => i.Paused, false));
        });
    }

    async Task Dispatch(bool expected = true)
    {
        await using var scope = fx.App.Services.CreateAsyncScope();
        var worker = ActivatorUtilities.CreateInstance<Delivery>(scope.ServiceProvider, clock);
        (await worker.Dispatch(default)).ShouldBe(expected);
    }

    async Task<Guid> Queue(int version, Guid? id = null, int secondsAgo = 0)
    {
        var row = new OutboxMessage
        {
            Id = Guid.NewGuid(), CompanyId = company, BookingId = id ?? booking,
            BookingVersion = version, Next = clock.Now.AddSeconds(-secondsAgo).UtcDateTime,
            Payload = $"booking={id ?? booking};version={version}"
        };
        await WithDb(db => { db.Outbox.Add(row); return db.SaveChangesAsync(); });
        return row.Id;
    }
    Task<OutboxMessage> Read(Guid id) => WithDb(db => db.Outbox.SingleAsync(x => x.Id == id));

    [Fact]
    public async Task LongOutageUsesOneProbeThenDrainsInBookingOrder()
    {
        var first = await Queue(1);
        fx.Receiver.Code = HttpStatusCode.ServiceUnavailable;
        await Dispatch();
        var body = fx.Receiver.Body;
        var signature = fx.Receiver.Signature;
        var second = await Queue(2, secondsAgo: 30);
        var third = await Queue(3, secondsAgo: 60);
        var other = await Queue(1, Guid.NewGuid());
        foreach (var seconds in new[] { 2, 4, 8, 16, 32, 120, 300, 900, 1800, 3600, 3600 })
        {
            var row = await Read(first);
            row.Failed.ShouldBeFalse();
            row.Next.ShouldBe(clock.Now.UtcDateTime.AddSeconds(seconds), TimeSpan.FromMilliseconds(1));
            clock.Now = clock.Now.AddSeconds(seconds - 1);
            await Dispatch(false);
            clock.Now = clock.Now.AddSeconds(1);
            await Dispatch();
            fx.Receiver.Body.ShouldBe(body);
            fx.Receiver.Signature.ShouldBe(signature);
        }
        (await Read(other)).Attempts.ShouldBe(0);
        (await Read(second)).Attempts.ShouldBe(0);
        fx.Receiver.Code = HttpStatusCode.OK;
        clock.Now = clock.Now.AddHours(1);
        await Dispatch();
        (await Read(first)).Sent.ShouldNotBeNull();
        await Dispatch();
        (await Read(second)).Sent.ShouldNotBeNull();
        (await Read(third)).Attempts.ShouldBe(0);
        await Dispatch();
        (await Read(third)).Sent.ShouldNotBeNull();
        await Dispatch();
        (await Read(other)).Sent.ShouldNotBeNull();
        await Dispatch(false);
    }

    [Fact]
    public async Task RejectedPayloadHoldsOnlyItsOwnBooking()
    {
        var first = await Queue(1);
        var second = await Queue(2, secondsAgo: 60);
        fx.Receiver.Code = HttpStatusCode.UnprocessableEntity;
        await Dispatch();
        (await Read(first)).Failed.ShouldBeTrue();
        var unrelated = await Queue(1, Guid.NewGuid());
        fx.Receiver.Code = HttpStatusCode.OK;
        await Dispatch();
        (await Read(unrelated)).Sent.ShouldNotBeNull();
        await Dispatch(false);
        clock.Now = clock.Now.AddHours(1);
        await Dispatch();
        (await Read(first)).Sent.ShouldNotBeNull();
        await Dispatch();
        (await Read(second)).Sent.ShouldNotBeNull();
    }

    [Fact]
    public async Task RetryAfterAndConcurrentWorkersAllowOnlyOneProbe()
    {
        var first = await Queue(1);
        fx.Receiver.Code = HttpStatusCode.TooManyRequests;
        fx.Receiver.RetryAfter = TimeSpan.FromMinutes(7);
        await Dispatch();
        var unrelated = await Queue(1, Guid.NewGuid());
        clock.Now = clock.Now.AddMinutes(6);
        await Dispatch(false);
        clock.Now = clock.Now.AddMinutes(1);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Receiver.BeforeReply = _ => { start.SetResult(); return release.Task.WaitAsync(TimeSpan.FromSeconds(10)); };
        fx.Receiver.Code = HttpStatusCode.OK;
        var probe = Dispatch();
        try
        {
            await start.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(Dispatch(false), Dispatch(false), Dispatch(false));
        }
        finally { release.TrySetResult(); await probe; }
        (await Read(first)).Attempts.ShouldBe(2);
        (await Read(unrelated)).Attempts.ShouldBe(0);
    }

    async Task Configure(bool paused = false)
    {
        using var support = fx.Support();
        (await support.PostAsJsonAsync($"/ops/crm/{company}", new { enabled = true, paused, url, key = "", secret = fx.Secret }))
            .EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task CorrectedSecretAndResumedChannelDoNotRequireManualReplay()
    {
        var first = await Queue(1);
        fx.Receiver.Code = HttpStatusCode.Unauthorized;
        await Dispatch();
        (await Read(first)).Failed.ShouldBeTrue();
        var next = await Queue(1, Guid.NewGuid());
        await Dispatch(false);
        await Configure(true);
        clock.Now = clock.Now.AddHours(2);
        await Dispatch(false);
        await Configure();
        fx.Receiver.Code = HttpStatusCode.OK;
        await Dispatch();
        await Dispatch();
        (await Read(first)).Sent.ShouldNotBeNull();
        (await Read(next)).Sent.ShouldNotBeNull();
    }

    [Fact]
    public async Task OutageDoesNotStopDeliveryForAnotherCompany()
    {
        var first = await Queue(1);
        fx.Receiver.Code = HttpStatusCode.ServiceUnavailable;
        await Dispatch();
        var other = await WithDb(db => db.Companies.SingleAsync(x => x.Id != company));
        var unrelated = Guid.NewGuid();
        try
        {
            await WithDb(async db =>
            {
                var source = await db.Integrations.SingleAsync(x => x.CompanyId == company);
                db.Integrations.Add(new IntegrationSettings { CompanyId = other.Id, Enabled = true,
                    KeyHash = Delivery.Hash(Guid.NewGuid().ToString()), Url = source.Url, ProtectedSecret = source.ProtectedSecret });
                db.Outbox.Add(new OutboxMessage { Id = unrelated, CompanyId = other.Id, Next = clock.Now.UtcDateTime,
                    BookingId = Guid.NewGuid(), BookingVersion = 1, Payload = "another company" });
                return await db.SaveChangesAsync();
            });
            fx.Receiver.Code = HttpStatusCode.OK;
            await Dispatch();
            (await Read(unrelated)).Sent.ShouldNotBeNull();
            (await Read(first)).Sent.ShouldBeNull();
            using var support = fx.Support();
            var overview = await support.GetStringAsync("/ops/crm");
            overview.ShouldContain("Ожидается восстановление связи");
        }
        finally { await WithDb(db => db.Integrations.Where(x => x.CompanyId == other.Id).ExecuteDeleteAsync()); }
    }

    [Fact]
    public async Task RepairDuringRequestCannotBeUndoneByLateFailure()
    {
        var first = await Queue(1);
        fx.Receiver.Code = HttpStatusCode.Forbidden;
        fx.Receiver.BeforeReply = _ => Configure();
        await Dispatch();
        fx.Receiver.BeforeReply = null;
        (await Read(first)).Failed.ShouldBeFalse();
        fx.Receiver.Code = HttpStatusCode.OK;
        await Dispatch();
        (await Read(first)).Sent.ShouldNotBeNull();
    }
}
