using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;

/// <summary>验证小地图相似变换的尺度、外推和局部锚点约束。</summary>
public sealed class MiniMapSimilarityTests
{
    /// <summary>分布跨过中心并覆盖多个方向的查询点。</summary>
    private static readonly Point2f[] _wide =
    [
        new(28, 43), new(72, 27), new(148, 35), new(184, 61), new(183, 155),
        new(138, 177), new(78, 168), new(42, 145), new(75, 101), new(144, 116)
    ];

    /// <summary>城镇、野外和缩放过渡按世界视域验收，覆盖不同截图分辨率和底图级别。</summary>
    [Theory]
    [InlineData(141, 125, 1)]
    [InlineData(212, 235, 2)]
    [InlineData(212, 345, 1)]
    [InlineData(424, 345, 2)]
    public void FitsNorthUpAtDifferentScales(int width, float worldSpan, float blockScale)
    {
        var source = _wide.Select(p => p * (width / 212f)).ToArray();
        var size = new Size(width, width);
        var expected = new Point2f(1800, 2300);
        var destination = Transform(source, size, expected, worldSpan * blockScale / width, 3);
        Array.Resize(ref source, source.Length + 1);
        Array.Resize(ref destination, destination.Length + 1);
        source[^1] = new Point2f(width / 2f, width / 2f);
        destination[^1] = new Point2f(100, 200);

        var actual = Feature2DExtensions.EstimateMiniMapCenter(source, destination, size, blockScale);

        Assert.InRange(actual.DistanceTo(expected), 0, 0.05);
    }

    /// <summary>一侧海岸线允许外推到凸包外；轻微匹配误差不会被透视项放大。</summary>
    [Fact]
    public void OneSidedCoastDoesNotAmplifyPerspectiveNoise()
    {
        var size = new Size(212, 212);
        Point2f[] source = [new(24, 82), new(48, 84), new(24, 130), new(48, 128),
            new(30, 94), new(42, 118), new(32, 122), new(40, 90), new(36, 103)];
        var expected = new Point2f(1712, 2000);
        var destination = source.Select(p =>
        {
            float x = p.X - 36, y = p.Y - 106;
            float denominator = 1 + 0.0025f * x;
            return new Point2f(1600 + 1.6f * x / denominator, 2000 + 1.6f * y / denominator);
        }).ToArray();

        var actual = Feature2DExtensions.EstimateMiniMapCenter(source, destination, size, 1);
        using var from = Mat.FromArray(source);
        using var to = Mat.FromArray(destination);
        using var fullTransform = Cv2.FindHomography(from, to, HomographyMethods.Ransac, 3);
        var projected = Cv2.PerspectiveTransform([new Point2f(106, 106)], fullTransform)[0];

        Assert.InRange(actual.DistanceTo(expected), 0, 1);
        Assert.True(projected.DistanceTo(expected) > 10);
    }

    /// <summary>拦截错误方向和超出物理视域的尺度。</summary>
    [Theory]
    [InlineData(90, 345)]
    [InlineData(180, 345)]
    [InlineData(0, 20)]
    [InlineData(0, 950)]
    public void RejectsImpossibleRotationAndScale(float angle, float worldSpan)
    {
        var size = new Size(212, 212);
        var destination = Transform(_wide, size, new Point2f(1800, 2300), worldSpan / size.Width, angle);
        Assert.Equal(default, Feature2DExtensions.EstimateMiniMapCenter(_wide, destination, size, 1));
    }

    /// <summary>精确重合的微小点团也不足以定位整张小地图。</summary>
    [Fact]
    public void RejectsTightlyClusteredInliers()
    {
        var size = new Size(212, 212);
        var clustered = _wide.Select(p => new Point2f(20, 30) + p * 0.02f).ToArray();
        var destination = Transform(clustered, size, new Point2f(1800, 2300), 1.6f, 0);
        Assert.Equal(default, Feature2DExtensions.EstimateMiniMapCenter(clustered, destination, size, 1));
    }

    /// <summary>六个内点可以支持正常短移动，传送后需要使用新落点作为锚点。</summary>
    [Fact]
    public void RejectsWeakAnchorJumpButAcceptsTheNewTeleportAnchor()
    {
        var size = new Size(212, 212);
        var source = _wide[..6];
        var expected = new Point2f(1800, 2300);
        var destination = Transform(source, size, expected, 3.2f, 0);
        var oldAnchor = expected - new Point2f(270, 0);
        Assert.Equal(default, Feature2DExtensions.EstimateMiniMapCenter(source, destination, size, 2, oldAnchor));
        Assert.Equal(default, Feature2DExtensions.EstimateMiniMapCenter(source, destination, size, 2, expected - new Point2f(140, 0)));
        Assert.InRange(Feature2DExtensions.EstimateMiniMapCenter(source, destination, size, 2, expected).DistanceTo(expected), 0, 0.05);
    }

    /// <summary>高置信强几何允许场景内相位之门/传送门类远距离跳变（≤500），超限仍拦截。</summary>
    [Fact]
    public void StrongGeometryAllowsInWorldPortalJumpUpTo500()
    {
        var size = new Size(212, 212);
        Point2f[] strong =
        [
            .._wide,
            new(52, 58), new(162, 52), new(166, 134), new(56, 162), new(106, 48)
        ];
        var expected = new Point2f(2400, 2800);
        var destination = Transform(strong, size, expected, 3.2f, 0.5f);

        // 250 世界单位（500 图像单位，blockScale=2）应放行；520 世界单位（1040 图像单位）仍拦截。
        var portalAnchor = expected - new Point2f(500, 0);
        var tooFarAnchor = expected - new Point2f(1040, 0);
        Assert.InRange(Feature2DExtensions.EstimateMiniMapCenter(strong, destination, size, 2, portalAnchor).DistanceTo(expected), 0, 0.05);
        Assert.Equal(default, Feature2DExtensions.EstimateMiniMapCenter(strong, destination, size, 2, tooFarAnchor));
    }

    /// <summary>在已知中心、尺度和角度下生成查询点对应的底图位置。</summary>
    private static Point2f[] Transform(Point2f[] source, Size size, Point2f center, float scale, float angle)
    {
        float a = scale * MathF.Cos(angle * MathF.PI / 180);
        float b = scale * MathF.Sin(angle * MathF.PI / 180);
        return source.Select(p =>
        {
            float x = p.X - size.Width / 2f, y = p.Y - size.Height / 2f;
            return center + new Point2f(a * x - b * y, b * x + a * y);
        }).ToArray();
    }
}
