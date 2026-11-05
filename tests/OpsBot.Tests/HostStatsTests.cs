using Microsoft.Extensions.Options;
using OpsBot.Chat;
using OpsBot.Services;

namespace OpsBot.Tests;

public class HostStatsTests
{
    [Theory]
    [InlineData("12345.67 2345.12\n", 12345.67)]
    [InlineData("0.00 0.00", 0)]
    [InlineData("86400", 86400)]
    public void The_uptime_is_the_first_number_of_proc_uptime(string text, double seconds)
    {
        Assert.True(HostStats.TryParseUptime(text, out var uptime));
        Assert.Equal(seconds, uptime.TotalSeconds, 0.001);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc 1.0")]
    [InlineData("-5 1")]
    public void A_wrong_text_is_not_an_uptime(string text) => Assert.False(HostStats.TryParseUptime(text, out _));

    [Fact]
    public void The_real_numbers_are_sane()
    {
        var stats = new HostStats(Options.Create(new OpsOptions { ServicesRoot = Path.GetTempPath() }), TimeProvider.System);

        Assert.True(stats.ServerUptime() > TimeSpan.Zero);
        Assert.True(stats.BotUptime() >= TimeSpan.Zero);
        Assert.All(stats.Disks(), disk =>
        {
            Assert.InRange(disk.Free, 0, disk.Total);
            Assert.True(disk.Total > 0);
        });
        Assert.Equal(stats.Disks().Count, stats.Disks().DistinctBy(d => (d.Total, d.Free)).Count());
    }

    [Theory]
    [InlineData(0, "0 Б", "0 B")]
    [InlineData(512, "512 Б", "512 B")]
    [InlineData(1536, "1.5 КБ", "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 ГБ", "5.0 GB")]
    [InlineData(3L * 1024 * 1024 * 1024 * 1024 * 1024, "3072.0 ТБ", "3072.0 TB")]
    public void A_size_is_in_the_units_of_the_language(long bytes, string uk, string en)
    {
        Assert.Equal(uk, Texts.Uk.Size(bytes));
        Assert.Equal(en, Texts.En.Size(bytes));
    }
}
