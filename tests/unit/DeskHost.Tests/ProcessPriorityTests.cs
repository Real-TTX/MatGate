using System.Diagnostics;
using Matgate.Agent;
using Xunit;

namespace Matgate.DeskHost.Tests;

// The agent raises a priority below normal (its old logon task said 7) and leaves every other one.
public sealed class ProcessPriorityTests
{
    [Theory]
    [InlineData(ProcessPriorityClass.Idle)]
    [InlineData(ProcessPriorityClass.BelowNormal)]
    public void A_priority_below_normal_is_raised_to_normal(ProcessPriorityClass current) =>
        Assert.Equal(ProcessPriorityClass.Normal, ProcessPriority.Raised(current));

    [Theory]
    [InlineData(ProcessPriorityClass.Normal)]
    [InlineData(ProcessPriorityClass.AboveNormal)]
    [InlineData(ProcessPriorityClass.High)]
    [InlineData(ProcessPriorityClass.RealTime)]
    public void Normal_or_higher_stays(ProcessPriorityClass current) =>
        Assert.Null(ProcessPriority.Raised(current));
}
