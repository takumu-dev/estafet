using Rcl;

namespace Estafet.Scheduler.Plugins.ArmRos2.Tests;

internal static class Ros
{
    /// <summary>scripts/check-csharp.sh does these tests again in an image that has ROS 2.</summary>
    public static void SkipTestWithoutRos() =>
        Assert.SkipUnless(RosEnvironment.IsLyrical, "This computer does not have ROS 2 Lyrical.");
}
