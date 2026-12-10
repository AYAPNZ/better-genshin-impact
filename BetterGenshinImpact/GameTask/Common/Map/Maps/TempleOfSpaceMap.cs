using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;
using System;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps;

/// <summary>
/// 空之神殿
/// </summary>
public class TempleOfSpaceMap : SceneBaseMap
{
    #region 每次地图扩大都要更新的参数

    static readonly int GameMapRows = 4; // 游戏坐标下地图块的行数
    static readonly int GameMapCols = 3; // 游戏坐标下地图块的列数
    static readonly int GameMapUpRows = 1; // 游戏坐标下 左上角离地图原点的行数(注意原点在0_0块的右下角)
    static readonly int GameMapLeftCols = 1; // 游戏坐标下 左上角离地图原点的列数(注意原点在0_0块的右下角)

    #endregion 每次地图扩大都要更新的参数

    static readonly int TempleOfSpaceMapImageBlockWidth = 1024;

    /// <summary>空之神殿的 1024 级底图，供 SIFT 特征生成与梯度兜底共用。</summary>
    private const string MapPath = "Assets/Map/TempleOfSpace/TempleOfSpace_0_1024.png";

    /// <summary>实测 156 像素有效圆对应底图约 257 像素，与截图分辨率无关。</summary>
    private const int TemplateSize = 257;

    /// <summary>梯度模板只接受锚点近旁的结果，限制重复海岸轮廓造成的跳点。</summary>
    private const int MaxStep = 44;

    /// <summary>首次局部 SIFT 拒识后才生成底图梯度。</summary>
    private static readonly Lazy<Mat> _gradientMap = new(() =>
    {
        using var map = Bv.ImRead(Global.Absolute(MapPath), ImreadModes.Grayscale);
        return ComputeGradientMagnitude(map);
    });

    public TempleOfSpaceMap() : base(type: MapTypes.TempleOfSpace,
        mapSize: new Size(GameMapCols * TempleOfSpaceMapImageBlockWidth, GameMapRows * TempleOfSpaceMapImageBlockWidth),
        mapOriginInImageCoordinate: new Point2f((GameMapLeftCols + 1) * TempleOfSpaceMapImageBlockWidth, (GameMapUpRows + 1) * TempleOfSpaceMapImageBlockWidth),
        mapImageBlockWidth: TempleOfSpaceMapImageBlockWidth,
        splitRow: GameMapRows,
        splitCol: GameMapCols)
    {
        ExtractAndSaveFeature(Global.Absolute(MapPath));
    }

    /// <summary>岛缘纹理极性反转时，用梯度幅值在锚点附近找回位置。</summary>
    public override Point2f GetMiniMapPosition(Mat greyMiniMapMat, float prevX, float prevY)
    {
        var position = base.GetMiniMapPosition(greyMiniMapMat, prevX, prevY);
        return position != default || greyMiniMapMat.Empty() || !HasMiniMapAnchor(prevX, prevY)
            ? position
            : MatchGradient(greyMiniMapMat, _gradientMap.Value, new Point2f(prevX, prevY));
    }

    /// <summary>在 1024 级底图的局部窗口，用圆环掩膜匹配极性无关的梯度幅值。</summary>
    internal static Point2f MatchGradient(Mat miniMap, Mat gradientMap, Point2f anchor)
    {
        int sourceSize = (int)Math.Round(Math.Min(miniMap.Width, miniMap.Height) * (156d / 212));
        if (sourceSize < 32)
        {
            return default;
        }

        // 搜索范围同时受锚点距离和底图边界限制。
        int halfSearch = TemplateSize / 2 + MaxStep;
        var search = new Rect((int)Math.Round(anchor.X) - halfSearch, (int)Math.Round(anchor.Y) - halfSearch,
            halfSearch * 2 + 1, halfSearch * 2 + 1).Intersect(new Rect(0, 0, gradientMap.Width, gradientMap.Height));
        if (search.Width < TemplateSize || search.Height < TemplateSize)
        {
            return default;
        }

        using var crop = new Mat(miniMap, new Rect((miniMap.Width - sourceSize) / 2,
            (miniMap.Height - sourceSize) / 2, sourceSize, sourceSize));
        using var grayBuffer = new Mat();
        if (crop.Channels() >= 3)
        {
            Cv2.CvtColor(crop, grayBuffer, crop.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        }

        using var resized = new Mat();
        Cv2.Resize(grayBuffer.Empty() ? crop : grayBuffer, resized, new Size(TemplateSize, TemplateSize),
            interpolation: sourceSize > TemplateSize ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var mask = new Mat(resized.Size(), MatType.CV_8UC1, Scalar.All(0));
        var center = new Point(TemplateSize / 2, TemplateSize / 2);
        Cv2.Circle(mask, center, 121, Scalar.All(255), -1);
        Cv2.Circle(mask, center, 37, Scalar.All(0), -1);

        // 遮蔽亮图标及白边的邻域，避免 Sobel 把这些边缘带进环形模板。
        using var bright = new Mat();
        Cv2.Compare(resized, Scalar.All(225), bright, CmpType.GE);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
        Cv2.Dilate(bright, bright, kernel);
        mask.SetTo(Scalar.All(0), bright);
        if (Cv2.CountNonZero(mask) < TemplateSize * TemplateSize / 4)
        {
            return default;
        }

        using var gradient = ComputeGradientMagnitude(resized);
        using var maskF = new Mat();
        mask.ConvertTo(maskF, MatType.CV_32FC1, 1d / 255);
        using var patch = new Mat(gradientMap, search);
        var (peak, score, margin) = HighPassZnccMatcher.MatchMaskedZncc(patch, gradient, maskF,
            minStd: 10, exclRadius: 8, out _);
        var position = new Point2f(search.X + peak.X + TemplateSize / 2f, search.Y + peak.Y + TemplateSize / 2f);
        return score >= 0.55f && margin >= 0.12f && position.DistanceTo(anchor) <= MaxStep ? position : default;
    }

    /// <summary>计算平滑的 Sobel 幅值，保留亮暗极性反转后的边缘强度。</summary>
    internal static Mat ComputeGradientMagnitude(Mat gray)
    {
        using var dx = new Mat();
        using var dy = new Mat();
        using var magnitude = new Mat();
        Cv2.Sobel(gray, dx, MatType.CV_32FC1, 1, 0, borderType: BorderTypes.Reflect101 | BorderTypes.Isolated);
        Cv2.Sobel(gray, dy, MatType.CV_32FC1, 0, 1, borderType: BorderTypes.Reflect101 | BorderTypes.Isolated);
        Cv2.Magnitude(dx, dy, magnitude);
        var result = new Mat();
        Cv2.GaussianBlur(magnitude, result, new Size(3, 3), 0.8);
        return result;
    }
}
