using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>在无大地图资产的条件下，验证局部定位的门控、楼层和锚点。</summary>
public sealed class SceneMiniMapWeatherTests
{
    /// <summary>合成目标补丁的精图左上角。</summary>
    private static readonly Point PatchOrigin = new(255, 245);

    /// <summary>用原地形截图验证开关前后的普通定位一致。</summary>
    [Fact]
    public void NormalFrameKeepsTheSqDiffResult()
    {
        using var fixture = new SceneFixture();
        var layer = fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(1, 0);
        var oldResult = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, enableWeatherFallback: false);
        fixture.Scene.PrevSuccessResult = default;

        var current = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, enableWeatherFallback: true);

        Assert.Equal(oldResult.ImagePos, current.ImagePos);
        Assert.Equal(oldResult.SqDiffConf, current.SqDiffConf);
        Assert.Equal(layer.LayerId, current.LayerId);
        Assert.True(current.GateVerifiable);
        Assert.InRange(current.GateZ, 0.60f, 1f);
        Assert.False(current.UsedFallback);
    }

    /// <summary>天气兜底覆盖第六层；后续遮挡帧不会清空或更改同一个锚点。</summary>
    [Fact]
    public void WeatherSearchChecksLayersBeyondTheFirstFiveAndKeepsAnchorOnRejection()
    {
        using var fixture = new SceneFixture();
        for (int i = 0; i < 5; i++)
        {
            fixture.AddLayer(i, seed: 100 + i);
        }

        var target = fixture.AddLayer(5);
        using var frame = fixture.RenderFrame(0.35, -35);
        var baseline = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, enableWeatherFallback: false);
        Assert.Equal(default, baseline.ImagePos);

        var recovered = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, enableWeatherFallback: true);

        Assert.True(recovered.UsedFallback);
        Assert.Equal(target.LayerId, recovered.LayerId);
        Assert.InRange(recovered.WorldPos.DistanceTo(fixture.WorldPosition), 0, 2);
        Assert.InRange(recovered.FallbackFineScore, 0.40f, 1f);
        Assert.InRange(recovered.FallbackIntraMargin, 0.15f, 2f);
        Assert.Same(target, fixture.Scene.PrevSuccessResult.Layer);
        var anchor = fixture.Scene.PrevSuccessResult;

        using var occlusion = new Mat(frame.Size(), MatType.CV_8UC3, new Scalar(36, 177, 85));
        var rejected = fixture.Scene.MatchLocalWithDiagnostics(occlusion, recovered.ImagePos, 2, enableWeatherFallback: true);
        Assert.True(rejected.UsedFallback);
        Assert.Equal(default, rejected.ImagePos);
        Assert.Same(target, fixture.Scene.PrevSuccessResult.Layer);
        Assert.Equal(anchor.MapPos, fixture.Scene.PrevSuccessResult.MapPos);
    }

    /// <summary>强漂白的雪地会触发天气兜底，保留原本被图标规则遮住的地形。</summary>
    [Fact]
    public void BrightSnowFrameRecoversTerrainForWeatherMatching()
    {
        using var fixture = new SceneFixture();
        var target = fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(0.50, 135, neutral: true);

        var result = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, enableWeatherFallback: true);

        Assert.True(result.UsedFallback);
        Assert.Equal(target.LayerId, result.LayerId);
        Assert.InRange(result.WorldPos.DistanceTo(fixture.WorldPosition), 0, 2);
    }

    /// <summary>同结构楼层依次验证上一层保留、色度消歧与无依据拒识。</summary>
    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, null)]
    public void CloseFloorsUseHistoryOrChromaAndRejectIndistinguishableMatches(bool usePrevious, bool differentChroma, int? floor)
    {
        using var fixture = new SceneFixture();
        fixture.AddLayer(0, differentChroma: differentChroma);
        var target = fixture.AddLayer(1);
        var anchor = fixture.Anchor;
        if (usePrevious)
        {
            fixture.Scene.PrevSuccessResult = new() { Layer = target, MapPos = fixture.WorldPosition };
            anchor = fixture.Scene.ConvertGenshinMapCoordinatesToImageCoordinates(fixture.WorldPosition);
        }

        using var frame = fixture.RenderFrame(0.35, -35);
        var result = fixture.Scene.MatchLocalWithDiagnostics(frame, anchor, 2, enableWeatherFallback: true);

        Assert.True(result.UsedFallback);
        Assert.Equal(floor, result.Floor);
        if (floor.HasValue)
        {
            Assert.InRange(result.WorldPos.DistanceTo(fixture.WorldPosition), 0, 2);
        }
        else
        {
            Assert.Equal(default, result.ImagePos);
            Assert.Null(fixture.Scene.PrevSuccessResult.Layer);
        }
    }

    /// <summary>管理同尺寸、固定比例的合成地图层和截图。</summary>
    private sealed class SceneFixture : IDisposable
    {
        /// <summary>普通材质的灰图底色和纹理。</summary>
        private readonly Mat _fine = CreateFine(297);

        /// <summary>已构造的合成图层。</summary>
        private readonly List<BaseMapLayerByTemplateMatch> _layers = [];

        /// <summary>待测场景。</summary>
        public SyntheticScene Scene { get; } = new();

        /// <summary>目标补丁中心的世界坐标。</summary>
        public Point2f WorldPosition => new(500 - PatchOrigin.X - 130, 500 - PatchOrigin.Y - 130);

        /// <summary>在真值附近发起局部搜索。</summary>
        public Point2f Anchor => Scene.ConvertGenshinMapCoordinatesToImageCoordinates(WorldPosition + new Point2f(10, -15));

        /// <summary>加入地形相同或独立的合成图层。</summary>
        public BaseMapLayerByTemplateMatch AddLayer(int floor, int? seed = null, bool differentChroma = false)
        {
            using var fine = seed.HasValue ? CreateFine(seed.Value) : new Mat(_fine, new Rect(new Point(), _fine.Size()));
            using var coarseGray = new Mat();
            Cv2.Resize(fine, coarseGray, new Size(156, 156), interpolation: InterpolationFlags.Area);
            using var coarse = Colorize(coarseGray, differentChroma ? new Scalar(16, -8, 3) : new Scalar(-20, 4, 0));
            var layer = new BaseMapLayerByTemplateMatch
            {
                Floor = floor,
                LayerId = $"synthetic-{floor}",
                CoarseColorMatcher = new FastSqDiffMatcher(coarse, new Size(52, 52)),
                Left = 500,
                Top = 500
            };
            layer.FineGrayMap.Dispose();
            layer.FineGrayMap = new Mat(fine, new Rect(new Point(), fine.Size()));
            _layers.Add(layer);
            Scene.Layers = _layers;
            return layer;
        }

        /// <summary>生成含暗化和指定天气亮度变化的完整小地图。</summary>
        public Mat RenderFrame(double factor, double offset, bool neutral = false)
        {
            using var patch = new Mat(_fine, new Rect(PatchOrigin, new Size(260, 260)));
            using var resized = new Mat();
            Cv2.Resize(patch, resized, new Size(156, 156), interpolation: InterpolationFlags.Area);
            resized.ConvertTo(resized, MatType.CV_8UC1, factor, offset);
            using var color = Colorize(resized, neutral ? Scalar.All(0) : new Scalar(-20, 4, 0));
            var frame = new Mat(212, 212, MatType.CV_8UC3, Scalar.All(0));
            using var placement = new Mat(frame, new Rect(28, 28, 156, 156));
            float[] steps = [18.632f, 20.157f, 24.093f, 34.617f, 38.566f, 41.94f, 47.654f, 51.087f, 58.561f, 63.925f, 67.759f, 71.77f, 75.214f];
            for (int y = 0; y < placement.Height; y++)
            {
                for (int x = 0; x < placement.Width; x++)
                {
                    int dx = x - 78, dy = y - 78;
                    float radius = MathF.Round(MathF.Sqrt(dx * dx + dy * dy));
                    float dark = (229 + steps.Count(step => radius >= step)) / 255f;
                    var pixel = color.At<Vec3b>(y, x);
                    placement.Set(y, x, new Vec3b((byte)MathF.Round(pixel.Item0 * dark),
                        (byte)MathF.Round(pixel.Item1 * dark), (byte)MathF.Round(pixel.Item2 * dark)));
                }
            }
            return frame;
        }

        /// <summary>在粗图尺度生成纹理后，以相同缩放关系生成精图。</summary>
        private static Mat CreateFine(int seed)
        {
            using var texture = HighPassZnccMatcherTests.Texture(156, 156, seed);
            var image = new Mat();
            Cv2.Resize(texture, image, new Size(780, 780), interpolation: InterpolationFlags.Cubic);
            return image;
        }

        /// <summary>添加可控色度，同时保留原灰度结构。</summary>
        private static Mat Colorize(Mat gray, Scalar shift)
        {
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            Cv2.Add(gray, Scalar.All(shift.Val0), b);
            Cv2.Add(gray, Scalar.All(shift.Val1), g);
            Cv2.Add(gray, Scalar.All(shift.Val2), r);
            var image = new Mat();
            Cv2.Merge([b, g, r], image);
            return image;
        }

        /// <summary>释放合成场景的地图数据。</summary>
        public void Dispose()
        {
            foreach (var layer in _layers)
            {
                layer.CoarseColorMatcher.Dispose();
                layer.FineGrayMap.Dispose();
            }
            _fine.Dispose();
        }
    }

    /// <summary>使用简单坐标系的独立模板场景。</summary>
    private sealed class SyntheticScene : SceneBaseMapByTemplateMatch
    {
        /// <summary>图像坐标原点为 (500, 500)，世界坐标和像素采用相同的单位。</summary>
        public SyntheticScene() : base(MapTypes.Teyvat, new Size(1000, 1000), new Point2f(500, 500), 1024, 1, 1)
        {
        }
    }
}
