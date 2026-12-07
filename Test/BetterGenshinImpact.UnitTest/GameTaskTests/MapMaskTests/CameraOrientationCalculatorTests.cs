using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>以合成白光扇形覆盖不同底色，验证视角算法和掩膜行为。</summary>
public sealed class CameraOrientationCalculatorTests
{
    /// <summary>中心裁剪后的小地图尺寸。</summary>
    private const int Size = MiniMapPreprocessorUtils.Size;

    /// <summary>雪地、深橙沙暴与普通地形均可恢复扇形角度。</summary>
    [Theory]
    [InlineData(235, 235, 235, 146.3f)]
    [InlineData(56, 121, 171, 359.2f)]
    [InlineData(88, 134, 110, 237.6f)]
    public void CartesianRecoversWhiteSector(int blue, int green, int red, float expected)
    {
        using var src = RenderSector(new Vec3b((byte)blue, (byte)green, (byte)red), expected);
        using var mask = new Mat(Size, Size, MatType.CV_8UC1, Scalar.All(0));
        using var calculator = new CameraOrientationCalculator();

        var (angle, confidence) = calculator.PredictRotation(src, mask, useNew: true);

        Assert.InRange(AngleError(angle, expected), 0f, 1.999f);
        Assert.InRange(confidence, 0.20f, 1f);
    }

    /// <summary>紧贴扇形边缘的已标记图标不会污染切向梯度。</summary>
    [Fact]
    public void CartesianIgnoresMaskedGradientNeighbors()
    {
        const float expected = 79.2f;
        using var src = RenderSector(new Vec3b(56, 121, 171), expected);
        using var mask = new Mat(Size, Size, MatType.CV_8UC1, Scalar.All(0));
        using var clean = src.Clone();
        // 错位的一像素亮线可落在中心差分的轴向邻点，与斜向切向端点分离。
        var start = new Point(94, 91);
        var end = new Point(130, 114);
        Cv2.Line(src, start, end, Scalar.All(255), 1);
        Cv2.Line(mask, start, end, Scalar.All(255), 1);
        Cv2.Circle(src, new Point(56, 128), 6, new Scalar(249, 245, 252), -1);
        Cv2.Circle(mask, new Point(56, 128), 6, Scalar.All(255), -1);
        using var calculator = new CameraOrientationCalculator();

        var (angle, confidence) = calculator.PredictRotation(src, mask, useNew: true);

        Assert.Equal(calculator.PredictRotation(clean, mask, useNew: true), (angle, confidence));
        Assert.InRange(AngleError(angle, expected), 0f, 1.999f);
        Assert.InRange(confidence, 0.20f, 1f);
    }

    /// <summary>浅色地形遮住大部分旧掩膜时，保留饱和白图标并恢复真实视角。</summary>
    [Fact]
    public void BrightTerrainIsNotDiscardedAsAnIcon()
    {
        const float expected = 146.3f;
        using var src = RenderSector(new Vec3b(235, 235, 235), expected);
        var icon = new Point(95, 91);
        Cv2.Circle(src, icon, 5, Scalar.All(255), -1);
        using var masks = new MaskCalculator();
        using var calculator = new CameraOrientationCalculator();

        var (firstCrop, originalMask) = masks.Process1(src);
        using var original = firstCrop;
        Assert.True(Cv2.CountNonZero(originalMask) > Size * Size * 0.60f);
        var (secondCrop, fixedMask) = masks.Process1(src, recoverBrightTerrain: true);
        using var recovered = secondCrop;
        var (angle, confidence) = calculator.PredictRotation(recovered, fixedMask, useNew: true);

        Assert.Equal(255, fixedMask.At<byte>(icon.Y, icon.X));
        Assert.InRange(AngleError(angle, expected), 0f, 1.999f);
        Assert.InRange(confidence, 0.20f, 1f);
    }

    /// <summary>黑屏、纯色背景和全遮挡都没有可用的扇形支持。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(235, 0)]
    [InlineData(128, 255)]
    public void CartesianReportsMissingSector(int brightness, int masked)
    {
        using var src = new Mat(Size, Size, MatType.CV_8UC3, Scalar.All(brightness));
        using var mask = new Mat(Size, Size, MatType.CV_8UC1, Scalar.All(masked));
        using var calculator = new CameraOrientationCalculator();

        var (angle, confidence) = calculator.PredictRotation(src, mask, useNew: true);

        Assert.InRange(angle, 0f, 360f);
        Assert.InRange(confidence, 0f, 0.001f);
    }

    /// <summary>同一个实例可以按帧切换到延迟初始化的旧版并切回。</summary>
    [Fact]
    public void CalculatorCanSwitchBetweenImplementations()
    {
        const float expected = 195.5f;
        using var src = RenderSector(new Vec3b(70, 123, 143), expected);
        using var mask = new Mat(Size, Size, MatType.CV_8UC1, Scalar.All(0));
        using var calculator = new CameraOrientationCalculator();

        var modern = calculator.PredictRotation(src, mask, useNew: true);
        var legacy = calculator.PredictRotation(src, mask, useNew: false);

        Assert.InRange(AngleError(modern.Item1, expected), 0f, 1.999f);
        Assert.InRange(legacy.Item1, 0f, 360f);
        Assert.True(float.IsFinite(legacy.Item2));
        Assert.NotEqual(modern, legacy);
        Assert.Equal(modern, calculator.PredictRotation(src, mask, useNew: true));
        Assert.Equal(legacy, calculator.PredictRotation(src, mask, useNew: false));
    }

    /// <summary>缺少朝向时不会把零度当作白光方向去除。</summary>
    [Fact]
    public void MissingAngleOnlyCompensatesOuterDarkening()
    {
        using var src = new Mat(Size, Size, MatType.CV_8UC3, new Scalar(50, 80, 120));
        using var calculator = new MaskCalculator();
        var (source1, _) = calculator.Process1(src);
        using var firstCrop = source1;
        var (unmodified, firstMask) = calculator.Process2(null);
        using var noSector = unmodified;
        using var mask1 = firstMask;
        var (source2, _) = calculator.Process1(src);
        using var secondCrop = source2;
        var (modified, secondMask) = calculator.Process2(0f);
        using var withSector = modified;
        using var mask2 = secondMask;
        int y = Size / 2, x = y + 30;

        Assert.True(noSector.At<Vec3b>(y, x).Item1 > src.At<Vec3b>(y, x).Item1);
        Assert.True(withSector.At<Vec3b>(y, x).Item1 < noSector.At<Vec3b>(y, x).Item1);
    }

    /// <summary>用游戏的暗化与白光混合曲线生成有少量地形变化的扇形。</summary>
    private static Mat RenderSector(Vec3b color, float angle)
    {
        var image = new Mat(Size, Size, MatType.CV_8UC3);
        float[] darkSteps = [18.632f, 20.157f, 24.093f, 34.617f, 38.566f, 41.94f, 47.654f, 51.087f, 58.561f, 63.925f, 67.759f, 71.77f, 75.214f];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int dx = x - Size / 2, dy = y - Size / 2;
                float radius = MathF.Sqrt(dx * dx + dy * dy);
                float direction = MathF.Atan2(dy, dx) * 180f / MathF.PI;
                float dark = (229 + darkSteps.Count(step => radius >= step)) / 255f;
                float opacity = AngleError(direction, angle) <= 45f ? Math.Clamp(1f - (137f + 1.43f * radius) / 255f, 0f, 1f) : 0f;
                float terrain = 2f * MathF.Sin(x * 0.21f) + 2f * MathF.Cos(y * 0.29f);
                image.Set(y, x, new Vec3b(Blend(color.Item0), Blend(color.Item1), Blend(color.Item2)));

                byte Blend(byte channel) => (byte)Math.Clamp(MathF.Round((channel + terrain) * dark * (1f - opacity) + 255f * opacity), 0, 255);
            }
        }

        return image;
    }

    /// <summary>计算跨越 0° 时的最小绝对角差。</summary>
    private static float AngleError(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360f));
}
