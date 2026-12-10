using System.Diagnostics;
using BetterGenshinImpact.GameTask.AutoPathing;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>验证步行续走只能由有效定位开启，且每段窗口有界。</summary>
public sealed class WalkPositionLossWindowTests
{
    /// <summary>无初始定位时停步，标记定位后续走，超时停步，恢复时重新计时。</summary>
    [Fact]
    public void ContinuesBrieflyAndReopensOnRecovery()
    {
        var window = new WalkPositionLossWindow();
        long second = Stopwatch.Frequency;
        Assert.False(window.CanContinue(second, 50, canWalk: true));
        window.RecordPosition(second);
        Assert.True(window.CanContinue(second * 2, 50, canWalk: true));
        Assert.False(window.CanContinue(second * 2 + second / 4, 50, canWalk: true));
        Assert.False(window.CanContinue(second * 3, 50, canWalk: true));
        window.RecordPosition(second * 3);
        Assert.True(window.CanContinue(second * 3 + second / 2, 50, canWalk: true));
    }

    /// <summary>临近路点或离开可步行的主界面立即关闭窗口。</summary>
    [Theory]
    [InlineData(24, true)]
    [InlineData(501, true)]
    [InlineData(50, false)]
    public void StopsImmediatelyWhenWalkingBecomesUnsafe(double distance, bool canWalk)
    {
        var window = new WalkPositionLossWindow();
        window.RecordPosition(0);
        Assert.False(window.CanContinue(1, distance, canWalk));
        Assert.False(window.CanContinue(2, 50, canWalk: true));
    }
}
