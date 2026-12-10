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

    /// <summary>定位掩膜把密集深灰墙线识别成图标时，预处理仍能估出扇形方向。</summary>
    [Fact]
    public void PreprocessorRecoversSectorOverRoofAndDarkWallLines()
    {
        const float expected = 184.3f;
        using var terrain = new Mat(Size, Size, MatType.CV_8UC3, Scalar.All(158));
        Cv2.Rectangle(terrain, new Rect(6, 20, 64, 86), Scalar.All(194), -1);
        for (int x = 5; x < 80; x += 5)
        {
            Cv2.Line(terrain, new Point(x, 0), new Point(x, Size - 1), Scalar.All(84 + x % 36));
        }
        using var src = RenderSector(terrain, expected);
        using var masks = new MaskCalculator();
        var (crop, iconMask) = masks.Process1(src);
        using var maskedCrop = crop;
        Assert.InRange(Cv2.CountNonZero(iconMask) / (float)(Size * Size), 0.40f, 0.60f);

        AssertPreprocessorRecoversSector(src, expected);
    }

    /// <summary>均匀的 230 灰阶雪地经定位掩膜大面积遮挡时，预处理仍能估角。</summary>
    [Fact]
    public void PreprocessorRecoversSectorOverUniformSnow()
    {
        const float expected = 318.7f;
        using var src = RenderSector(new Vec3b(230, 230, 230), expected, textured: false);
        using var masks = new MaskCalculator();
        var (crop, iconMask) = masks.Process1(src);
        using var maskedCrop = crop;
        Assert.True(Cv2.CountNonZero(iconMask) > Size * Size * 0.60f);

        AssertPreprocessorRecoversSector(src, expected);
    }

    /// <summary>随机噪声与黑白二分图都缺少与白光扇形相符的边界。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CartesianReportsLowConfidenceWithoutSectorBoundaries(bool noise)
    {
        using var src = new Mat(Size, Size, MatType.CV_8UC3, Scalar.All(0));
        if (noise)
        {
            var random = new Random(4024);
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    src.Set(y, x, new Vec3b((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
                }
            }
        }
        else
        {
            Cv2.Rectangle(src, new Rect(Size / 2, 0, Size / 2, Size), Scalar.All(255), -1);
        }
        using var calculator = new CameraOrientationCalculator();

        var (_, confidence) = calculator.PredictRotation(src, null, useNew: true);

        Assert.True(confidence < 0.05f, $"置信度 {confidence:F4} 应低于 0.05。");
    }

    /// <summary>高对比度图标直接盖住一条扇形边界射线时，无掩膜估角仍然准确。</summary>
    [Fact]
    public void CartesianRecoversSectorWhenIconCoversBoundaryWithoutMask()
    {
        const float expected = 79.2f;
        using var src = RenderSector(new Vec3b(56, 121, 171), expected);
        float ray = (expected + 45f) * MathF.PI / 180f;
        var icon = new Point(Size / 2 + (int)MathF.Round(37f * MathF.Cos(ray)),
                             Size / 2 + (int)MathF.Round(37f * MathF.Sin(ray)));
        Cv2.Circle(src, icon, 9, Scalar.All(0), -1);
        Cv2.Circle(src, icon, 7, Scalar.All(255), -1);
        using var calculator = new CameraOrientationCalculator();

        var (angle, confidence) = calculator.PredictRotation(src, null, useNew: true);

        float error = AngleError(angle, expected);
        Assert.True(error < 3f, $"角度误差 {error:F3}° 应小于 3°。");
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
        Assert.Equal(legacy, calculator.PredictRotation(src, null, useNew: false));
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

    /// <summary>将扇形放进 1080p 的完整小地图，验证新版预处理的中心裁剪及估角。</summary>
    private static void AssertPreprocessorRecoversSector(Mat sector, float expected)
    {
        const int border = (212 - Size) / 2;
        using var miniMap = new Mat();
        Cv2.CopyMakeBorder(sector, miniMap, border, border, border, border, BorderTypes.Constant);
        using var preprocessor = new MiniMapPreprocessor();

        var (angle, confidence) = preprocessor.PredictRotationWithConfidence(miniMap);

        float error = AngleError(angle, expected);
        Assert.True(error < 2f, $"角度误差 {error:F3}° 应小于 2°。");
        Assert.InRange(confidence, 0.20f, 1f);
    }

    /// <summary>在固定底色上生成白光扇形，按需加入少量地形纹理。</summary>
    private static Mat RenderSector(Vec3b color, float angle, bool textured = true)
    {
        using var terrain = new Mat(Size, Size, MatType.CV_8UC3, new Scalar(color.Item0, color.Item1, color.Item2));
        return RenderSector(terrain, angle, textured);
    }

    /// <summary>将游戏的暗化与白光混合曲线应用到合成地形。</summary>
    private static Mat RenderSector(Mat terrain, float angle, bool textured = false)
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
                var color = terrain.At<Vec3b>(y, x);
                float texture = textured ? 2f * MathF.Sin(x * 0.21f) + 2f * MathF.Cos(y * 0.29f) : 0f;
                image.Set(y, x, new Vec3b(Blend(color.Item0), Blend(color.Item1), Blend(color.Item2)));

                byte Blend(byte channel) => (byte)Math.Clamp(MathF.Round((channel + texture) * dark * (1f - opacity) + 255f * opacity), 0, 255);
            }
        }

        return image;
    }

    /// <summary>计算跨越 0° 时的最小绝对角差。</summary>
    private static float AngleError(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360f));
}
