using BetterGenshinImpact.GameTask.Common.Map.Maps;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>验证空之神殿梯度兜底的极性、缩放和拒识门槛。</summary>
public sealed class TempleMiniMapGradientTests
{
    /// <summary>明暗反相的岛缘及遮挡图标不会影响三种分辨率下的定位。</summary>
    [Theory]
    [InlineData(141)]
    [InlineData(212)]
    [InlineData(424)]
    public void FindsAnIslandAfterPolarityReversal(int frameSize)
    {
        using var map = CreateIsland();
        using var gradient = TempleOfSpaceMap.ComputeGradientMagnitude(map);
        var expected = new Point2f(244.5f, 283.5f);
        using var patch = new Mat(map, new Rect(116, 155, 257, 257));
        using var inverted = new Mat();
        patch.ConvertTo(inverted, MatType.CV_8UC1, -1, 235);
        int diameter = (int)Math.Round(frameSize * (156d / 212));
        int offset = (frameSize - diameter) / 2;
        using var frame = new Mat(frameSize, frameSize, MatType.CV_8UC1, Scalar.All(0));
        using var placement = new Mat(frame, new Rect(offset, offset, diameter, diameter));
        Cv2.Resize(inverted, placement, placement.Size(), interpolation: InterpolationFlags.Area);
        Cv2.Circle(placement, new Point(diameter / 2, diameter / 2), diameter / 10, Scalar.All(255), -1);
        Cv2.Circle(placement, new Point(diameter / 2, diameter / 4), diameter / 28, Scalar.All(250), -1);

        var actual = TempleOfSpaceMap.MatchGradient(frame, gradient, expected + new Point2f(12, -9));

        Assert.InRange(actual.DistanceTo(expected), 0, 1.5);
        Assert.Equal(default, TempleOfSpaceMap.MatchGradient(frame, gradient, expected + new Point2f(36, 36)));
    }

    /// <summary>拒绝黑屏、均匀亮底、白屏和随机噪声。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(195)]
    [InlineData(255)]
    [InlineData(-1)]
    public void RejectsFramesWithoutMatchingTerrain(int value)
    {
        using var map = CreateIsland();
        using var gradient = TempleOfSpaceMap.ComputeGradientMagnitude(map);
        using var frame = new Mat(212, 212, MatType.CV_8UC3, Scalar.All(Math.Max(value, 0)));
        if (value < 0)
        {
            var rng = new Random(42);
            for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
            {
                var intensity = (byte)rng.Next(256);
                frame.Set(y, x, new Vec3b(intensity, intensity, intensity));
            }
        }

        Assert.Equal(default, TempleOfSpaceMap.MatchGradient(frame, gradient, new Point2f(244, 283)));
    }

    /// <summary>生成暗虚空、多个方向的岛缘和少量内部地形。</summary>
    private static Mat CreateIsland()
    {
        var map = new Mat(520, 520, MatType.CV_8UC1, Scalar.All(40));
        Cv2.FillPoly(map, [[new Point(168, 206), new(230, 178), new(285, 205), new(308, 254),
            new(274, 295), new(288, 361), new(230, 387), new(190, 346), new(160, 265)]], Scalar.All(144));
        Cv2.Ellipse(map, new Point(219, 243), new Size(34, 16), 28, 0, 360, Scalar.All(115), -1);
        Cv2.Ellipse(map, new Point(245, 340), new Size(23, 15), -38, 0, 360, Scalar.All(177), -1);
        return map;
    }
}
