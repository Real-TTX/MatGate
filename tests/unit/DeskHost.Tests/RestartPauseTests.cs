using Matgate.Agent.Screen;
using Xunit;

namespace Matgate.DeskHost.Tests;

// A stream of a Mac's screen that ends by itself: each new one may be a question at the Mac, so they get rarer.
public sealed class RestartPauseTests
{
    [Fact]
    public void Tries_that_fail_one_after_the_other_get_rarer()
    {
        var pause = new RestartPause();
        Assert.Equal(0, pause.Left(1000));

        pause.Ended(0, 1000);
        Assert.Equal(1000, pause.Left(1000));
        Assert.Equal(0, pause.Left(2000));

        pause.Ended(0, 2000);
        Assert.Equal(10_000, pause.Left(2000));
        pause.Ended(500, 12_000);
        Assert.Equal(60_000, pause.Left(12_000));
        pause.Ended(500, 72_000);
        Assert.Equal(60_000, pause.Left(72_000));
    }

    [Fact]
    public void One_that_ran_for_a_while_starts_afresh()
    {
        var pause = new RestartPause();
        pause.Ended(0, 1000);
        pause.Ended(0, 2000);
        pause.Ended(120_000, 200_000);
        Assert.Equal(1000, pause.Left(200_000));

        pause.Ended(0, 201_000);
        pause.Ended(0, 211_000);
        Assert.Equal(0, pause.Left(400_000));
        pause.Ended(0, 400_000);
        Assert.Equal(1000, pause.Left(400_000));
    }
}
