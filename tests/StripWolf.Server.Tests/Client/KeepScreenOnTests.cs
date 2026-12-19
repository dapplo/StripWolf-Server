using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The reader's "keep the screen on" choice as stored in the browser</summary>
public class KeepScreenOnTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(60, 60)]
    [InlineData(-1, -1)]
    public void A_choice_stays_as_it_is(int stored, int expected) => Assert.Equal(expected, KeepScreenOn.Normalized(stored));

    [Theory]
    [InlineData(1, 5)]
    [InlineData(7, 10)]
    [InlineData(45, 60)]
    [InlineData(500, KeepScreenOn.Always)]
    [InlineData(-7, KeepScreenOn.Always)]
    public void Any_other_value_becomes_the_next_longer_choice(int stored, int expected) => Assert.Equal(expected, KeepScreenOn.Normalized(stored));

    [Fact]
    public void The_default_is_one_of_the_choices() => Assert.Contains(KeepScreenOn.DefaultMinutes, KeepScreenOn.Choices);
}
