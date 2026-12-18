namespace Murmur.Core.Tests;

/// <summary>A clock the test moves by hand. Its local time zone is UTC, so
/// tests that read local time give the same answer on any machine.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public void Advance(int ms) => _now = _now.AddMilliseconds(ms);
}
