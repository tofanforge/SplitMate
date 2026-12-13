using Microsoft.Extensions.Caching.Memory;
using SplitMate.Application.Common;
using SplitMate.Infrastructure.Services;

namespace SplitMate.UnitTests;

public class PhoneLoginTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (PhoneCodeStore Store, FakeClock Clock) NewStore()
    {
        var clock = new FakeClock();
        return (new PhoneCodeStore(new MemoryCache(new MemoryCacheOptions()), clock), clock);
    }

    [Theory]
    [InlineData("+91 98765-43210", "+919876543210")]
    [InlineData("+1 (415) 555-0100", "+14155550100")]
    public void Normalize_keeps_digits_and_country_code(string input, string expected) =>
        Assert.Equal(expected, PhoneNumbers.Normalize(input));

    [Theory]
    [InlineData("9876543210")]
    [InlineData("+0123456789")]
    [InlineData("")]
    public void Normalize_rejects_numbers_without_country_code(string input) =>
        Assert.Throws<ValidationException>(() => PhoneNumbers.Normalize(input));

    [Fact]
    public void Phone_only_email_is_hidden()
    {
        var email = PhoneNumbers.PhoneOnlyEmail("+919876543210");
        Assert.True(PhoneNumbers.IsPhoneOnlyEmail(email));
        Assert.Equal("", PhoneNumbers.VisibleEmail(email));
        Assert.Equal("a@b.com", PhoneNumbers.VisibleEmail("a@b.com"));
    }

    [Fact]
    public void Correct_code_works_once()
    {
        var (store, _) = NewStore();
        var code = store.Issue("+919876543210");
        Assert.Matches(@"^\d{6}$", code);
        Assert.False(store.Verify("+919876543210", code == "000000" ? "111111" : "000000"));
        Assert.True(store.Verify("+919876543210", code));
        Assert.False(store.Verify("+919876543210", code));
    }

    [Fact]
    public void Code_expires_after_five_minutes()
    {
        var (store, clock) = NewStore();
        var code = store.Issue("+919876543210");
        clock.Now += TimeSpan.FromMinutes(6);
        Assert.False(store.Verify("+919876543210", code));
    }

    [Fact]
    public void Code_is_locked_after_five_wrong_tries()
    {
        var (store, _) = NewStore();
        var code = store.Issue("+919876543210");
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < 5; i++) Assert.False(store.Verify("+919876543210", wrong));
        Assert.False(store.Verify("+919876543210", code));
    }

    [Fact]
    public void Resend_waits_thirty_seconds_and_is_capped_per_hour()
    {
        var (store, clock) = NewStore();
        store.Issue("+919876543210");
        Assert.Throws<ValidationException>(() => store.Issue("+919876543210"));
        for (var i = 0; i < 4; i++)
        {
            clock.Now += TimeSpan.FromSeconds(31);
            store.Issue("+919876543210");
        }
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Throws<ValidationException>(() => store.Issue("+919876543210"));
    }

    [Fact]
    public void Registration_ticket_is_single_use()
    {
        var (store, _) = NewStore();
        var token = store.CreateRegistration("+919876543210");
        Assert.Equal("+919876543210", store.TakeRegistration(token));
        Assert.Null(store.TakeRegistration(token));
        Assert.Null(store.TakeRegistration("nope"));
    }
}
