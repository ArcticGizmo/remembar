using Remembar.Reminders;

namespace Remembar.Tests;

public class ReminderOffsetsTests
{
    [Theory]
    [InlineData(0, 0, OffsetUnit.Minutes)]
    [InlineData(15, 15, OffsetUnit.Minutes)]
    [InlineData(90, 90, OffsetUnit.Minutes)]
    [InlineData(120, 2, OffsetUnit.Hours)]
    [InlineData(1440, 1, OffsetUnit.Days)]
    [InlineData(2160, 36, OffsetUnit.Hours)]
    [InlineData(10080, 1, OffsetUnit.Weeks)]
    public void Split_uses_the_largest_exact_unit(int minutes, int amount, OffsetUnit unit)
    {
        Assert.Equal((amount, unit), ReminderOffsets.Split(minutes));
        Assert.Equal(minutes, ReminderOffsets.Join(amount, unit));
    }

    [Theory]
    [InlineData(0, "At the due time")]
    [InlineData(1, "1 minute before")]
    [InlineData(60, "1 hour before")]
    [InlineData(2880, "2 days before")]
    [InlineData(20160, "2 weeks before")]
    public void Describes_an_offset(int minutes, string text) => Assert.Equal(text, ReminderOffsets.Describe(minutes));

    [Fact]
    public void Summarises_a_list_furthest_first()
    {
        Assert.Equal("1 day before, 1 hour before", ReminderOffsets.Summary([60, 1440]));
        Assert.Equal("No reminders", ReminderOffsets.Summary([]));
    }

    [Fact]
    public void Normalise_sorts_dedupes_and_clamps() =>
        Assert.Equal([1440, 60, 0], ReminderOffsets.Normalise([60, 1440, 60, -5]));
}
