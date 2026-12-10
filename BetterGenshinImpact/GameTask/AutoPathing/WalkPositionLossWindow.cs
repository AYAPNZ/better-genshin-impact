using System;
using System.Diagnostics;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>在地面步行段短暂失去小地图定位时，限制继续沿原航向行进的时间。</summary>
internal struct WalkPositionLossWindow
{
    /// <summary>离上一次有效坐标最多续走的时间。</summary>
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(1.2);

    /// <summary>距离在路径点的图像坐标系中计量，需为到点和松键留出余量。</summary>
    private const double MinRemainingDistance = 24;

    /// <summary>上一次允许用作续走依据的有效定位时刻。</summary>
    private long? _lastPositionAt;

    /// <summary>定位成功后重新开始计时。</summary>
    public void RecordPosition(long timestamp) => _lastPositionAt = timestamp;

    /// <summary>退出后保持停步，直到重新取得位置。</summary>
    public void Stop() => _lastPositionAt = null;

    /// <summary>继续步行需要安全画面、剩余距离与仍在有效期内的定位。</summary>
    public bool CanContinue(long timestamp, double remainingDistance, bool canWalk)
    {
        if (canWalk && remainingDistance is > MinRemainingDistance and <= 500 && _lastPositionAt is { } last &&
            Stopwatch.GetElapsedTime(last, timestamp) < Duration)
        {
            return true;
        }

        Stop();
        return false;
    }
}
