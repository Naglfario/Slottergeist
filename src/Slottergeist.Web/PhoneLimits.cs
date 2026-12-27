using System.Threading.RateLimiting;

namespace Slottergeist.Web;

// The IP policies run before model binding. This second limit uses a validated, normalized phone.
public sealed class PhoneLimits : IDisposable
{
    readonly PartitionedRateLimiter<(string Phone, bool Sending)> limiter =
        PartitionedRateLimiter.Create<(string Phone, bool Sending), (string Phone, bool Sending)>(
            key => RateLimitPartition.GetFixedWindowLimiter(key, k => new FixedWindowRateLimiterOptions
            {
                PermitLimit = k.Sending ? 5 : 10,
                Window = TimeSpan.FromMinutes(1)
            }));

    public bool Allow(string phone, bool sending = false)
    {
        using var lease = limiter.AttemptAcquire((phone, sending));
        return lease.IsAcquired;
    }

    public void Dispose() => limiter.Dispose();
}
