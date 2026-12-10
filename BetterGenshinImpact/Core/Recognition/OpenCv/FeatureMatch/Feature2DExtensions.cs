using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OpenCv.Model;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

public static class Feature2DExtensions
{
    private static readonly Dictionary<DescriptorMatcherType, DescriptorMatcher> MatcherFactory = new()
    {
        { DescriptorMatcherType.BruteForce, DescriptorMatcher.Create(DescriptorMatcherType.BruteForce.ToString()) },
        { DescriptorMatcherType.FlannBased, DescriptorMatcher.Create(DescriptorMatcherType.FlannBased.ToString()) }
    };

    private static DescriptorMatcher GetMatcher(DescriptorMatcherType type)
    {
        return MatcherFactory[type];
    }

    #region 生成并保存特征

    public static void SaveFeatures(this Feature2D feature2D, string trainImagePath, string trainKeyPointsPath, string trainDescriptorsPath)
    {
        Mat trainDescriptors = new();
        var img = Bv.ImRead(trainImagePath, ImreadModes.Grayscale);

        feature2D.DetectAndCompute(img, null, out var trainKeyPoints, trainDescriptors);

        FeatureStorageHelper.SaveKeyPointArray(trainKeyPoints, trainKeyPointsPath);
        FeatureStorageHelper.SaveDescMat(trainDescriptors, trainDescriptorsPath);
    }

    #endregion

    #region 普通匹配

    /// <summary>
    /// 用于从训练图像和查询图像中找到匹配的特征点，计算透视变换并确定查询图像的中心点在训练图像中的位置。
    /// </summary>
    /// <param name="feature2D"></param>
    /// <param name="trainKeyPoints">训练图像中的关键点集合。</param>
    /// <param name="trainDescriptors">训练图像的特征描述子。</param>
    /// <param name="queryMat">查询图像的 Mat 对象。</param>
    /// <param name="queryMatMask">查询图像的 Mask，用于限定检测特征的区域。</param>
    /// <param name="matcherType">描述符匹配器的类型，默认为 DescriptorMatcherType.FlannBased</param>
    /// <returns></returns>
    public static Point2f Match(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased)
    {
        SpeedTimer speedTimer = new();

        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");

        var matches = GetMatcher(matcherType).Match(queryDescriptors, trainDescriptors);
        //Finding the Minimum and Maximum Distance
        double minDistance = 1000; //Backward approximation
        double maxDistance = 0;
        for (int i = 0; i < queryDescriptors.Rows; i++)
        {
            double distance = matches[i].Distance;
            if (distance > maxDistance)
            {
                maxDistance = distance;
            }

            if (distance < minDistance)
            {
                minDistance = distance;
            }
        }

        // Debug.WriteLine($"max distance : {maxDistance}");
        // Debug.WriteLine($"min distance : {minDistance}");

        var pointsQuery = new List<Point2f>();
        var pointsTrain = new List<Point2f>();
        //Screening better matching points
        // var goodMatches = new List<DMatch>();
        for (int i = 0; i < queryDescriptors.Rows; i++)
        {
            double distance = matches[i].Distance;
            if (distance < Math.Max(minDistance * 2, 0.02))
            {
                pointsQuery.Add(queryKeyPoints[matches[i].QueryIdx].Pt);
                pointsTrain.Add(trainKeyPoints[matches[i].TrainIdx].Pt);
                //Compression of new ones with distances less than ranges DMatch
                // goodMatches.Add(matches[i]);
            }
        }

        speedTimer.Record("FlannMatch");

        // var outMat = new Mat();

        // algorithm RANSAC Filter the matched results
        var pQuery = pointsQuery.ToPoint2d();
        var pTrain = pointsTrain.ToPoint2d();
        var outMask = new Mat();
        // If the original matching result is null, Skip the filtering step
        if (pQuery.Count > 0 && pTrain.Count > 0)
        {
            var hMat = Cv2.FindHomography(pQuery, pTrain, HomographyMethods.Ransac, mask: outMask);
            speedTimer.Record("FindHomography");

            // 1. 计算查询图像的中心点
            var queryCenterPoint = new Point2f(queryMat.Cols / 2f, queryMat.Rows / 2f);

            // 2. 使用单应矩阵进行透视变换
            Point2f[] queryCenterPoints = [queryCenterPoint];
            Point2f[] transformedCenterPoints = Cv2.PerspectiveTransform(queryCenterPoints, hMat);

            // 3. 获取变换后的中心点
            var trainCenterPoint = transformedCenterPoints[0];
            speedTimer.Record("PerspectiveTransform");
            speedTimer.DebugPrint();
            return trainCenterPoint;
        }

        speedTimer.DebugPrint();
        return new Point2f();
    }

    #endregion 普通匹配

    #region Knn匹配

    /// <summary>
    /// https://github.com/tignioj/minimap/blob/main/matchmap/sifttest/sifttest5.py
    /// Copilot 生成
    /// </summary>
    /// <returns></returns>
    public static Point2f KnnMatch(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased)
    {
        SpeedTimer speedTimer = new();
        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");
        if (queryKeyPoints.Length == 0 || queryDescriptors.Empty())
        {
            // 查询图未检测到任何特征点时，空描述子会让 knnMatch 抛出 OpenCVException（type=0），直接按匹配失败处理
            return new Point2f();
        }

        var matches = GetMatcher(matcherType).KnnMatch(queryDescriptors, trainDescriptors, k: 2);
        speedTimer.Record("FlannMatch");

        // 应用比例测试来过滤匹配点
        List<DMatch> goodMatches = [];
        foreach (var match in matches)
        {
            if (match.Length == 2 && match[0].Distance < 0.75 * match[1].Distance)
            {
                goodMatches.Add(match[0]);
            }
        }

        if (goodMatches.Count < 7)
        {
            return new Point2f();
        }

        // 获取匹配点的坐标
        var srcPts = goodMatches.Select(m => queryKeyPoints[m.QueryIdx].Pt).ToArray();
        var dstPts = goodMatches.Select(m => trainKeyPoints[m.TrainIdx].Pt).ToArray();

        speedTimer.Record("GetGoodMatchPoints");

        // 使用RANSAC找到变换矩阵
        var mask = new Mat();
        var hMat = Cv2.FindHomography(srcPts.ToList().ToPoint2d(), dstPts.ToList().ToPoint2d(), HomographyMethods.Ransac, 3.0, mask);
        if (hMat.Empty())
        {
            return new Point2f();
        }

        speedTimer.Record("FindHomography");

        // 计算小地图的中心点
        var h = queryMat.Rows;
        var w = queryMat.Cols;
        var centerPoint = new Point2f(w / 2f, h / 2f);
        Point2f[] centerPoints = [centerPoint];
        Point2f[] transformedCenter = Cv2.PerspectiveTransform(centerPoints, hMat);

        speedTimer.Record("PerspectiveTransform");
        speedTimer.DebugPrint();
        // 返回小地图在大地图中的中心坐标
        return transformedCenter[0];
    }

    /// <summary>用北朝上小地图的相似变换定位查询图中心。</summary>
    internal static Point2f KnnMatchMiniMapSimilarity(this Feature2D feature2D, KeyPoint[] trainKeyPoints,
        Mat trainDescriptors, Mat queryMat, float blockScale, Point2f? anchor = null)
    {
        if (trainDescriptors.Rows < 2 || queryMat.Empty())
        {
            return default;
        }

        using var queryDescriptors = new Mat();
        feature2D.DetectAndCompute(queryMat, null!, out var queryKeyPoints, queryDescriptors);
        if (queryDescriptors.Rows < 6)
        {
            return default;
        }

        var matcher = GetMatcher(anchor.HasValue ? DescriptorMatcherType.BruteForce : DescriptorMatcherType.FlannBased);
        var matches = matcher.KnnMatch(queryDescriptors, trainDescriptors, k: 2);
        var source = new List<Point2f>();
        var destination = new List<Point2f>();
        foreach (var pair in matches)
        {
            if (pair.Length == 2 && pair[0].Distance < 0.75 * pair[1].Distance)
            {
                source.Add(queryKeyPoints[pair[0].QueryIdx].Pt);
                destination.Add(trainKeyPoints[pair[0].TrainIdx].Pt);
            }
        }

        return EstimateMiniMapCenter(source.ToArray(), destination.ToArray(), queryMat.Size(), blockScale, anchor);
    }

    /// <summary>拟合并验证小地图到特征底图的平移、统一缩放和小角度旋转。</summary>
    internal static Point2f EstimateMiniMapCenter(Point2f[] source, Point2f[] destination, Size querySize,
        float blockScale, Point2f? anchor = null)
    {
        if (source.Length < 6)
        {
            return default;
        }

        using var from = Mat.FromArray(source);
        using var to = Mat.FromArray(destination);
        using var inliers = new Mat();
        using var transform = Cv2.EstimateAffinePartial2D(from, to, inliers,
            RobustEstimationAlgorithms.RANSAC, ransacReprojThreshold: 3.0);
        if (transform.Empty())
        {
            return default;
        }

        double a = transform.At<double>(0, 0), b = transform.At<double>(1, 0);
        double tx = transform.At<double>(0, 2), ty = transform.At<double>(1, 2);
        double worldSpan = Math.Sqrt(a * a + b * b) * querySize.Width / blockScale;
        double rotationDeg = Math.Atan2(b, a) * 180 / Math.PI;
        if (!(worldSpan is >= 40 and <= 900) || Math.Abs(rotationDeg) > 10)
        {
            return default;
        }

        // 同一位置的不同 SIFT 方向描述子只算一个物理内点。
        var distinctSource = new HashSet<Point2f>();
        var distinctDestination = new HashSet<Point2f>();
        double sumX = 0, sumY = 0, sumSquares = 0, squaredError = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (inliers.At<byte>(i, 0) == 0 || distinctSource.Contains(source[i]) ||
                !distinctDestination.Add(destination[i]))
            {
                continue;
            }

            distinctSource.Add(source[i]);
            double x = source[i].X, y = source[i].Y;
            double dx = a * x - b * y + tx - destination[i].X;
            double dy = b * x + a * y + ty - destination[i].Y;
            sumX += x;
            sumY += y;
            sumSquares += x * x + y * y;
            squaredError += dx * dx + dy * dy;
        }

        int count = distinctSource.Count;
        double rmsWorldError = count > 0 ? Math.Sqrt(squaredError / count) / blockScale : double.PositiveInfinity;
        if (count < 6 || rmsWorldError > 2.5)
        {
            return default;
        }

        // 用相对视域的分布半径约束外推，允许中心落在正常单侧纹理之外。
        double cx = querySize.Width / 2.0, cy = querySize.Height / 2.0;
        double meanX = sumX / count, meanY = sumY / count;
        double spreadSquared = sumSquares / count - meanX * meanX - meanY * meanY;
        double offsetSquared = (cx - meanX) * (cx - meanX) + (cy - meanY) * (cy - meanY);
        if (spreadSquared < Math.Pow(querySize.Width * 0.06, 2) || offsetSquared > 16 * spreadSquared)
        {
            return default;
        }

        var center = new Point2f((float)(a * cx - b * cy + tx), (float)(b * cx + a * cy + ty));
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y))
        {
            return default;
        }

        // 弱/中等几何限制短跳变以防雪地错配污染锚点；高置信强几何放宽至 500 以兼容场景内相位之门/传送门。
        bool wideSpread = spreadSquared >= Math.Pow(querySize.Width * 0.12, 2);
        double maxStep = count >= 15 && wideSpread && rmsWorldError <= 1.5 && Math.Abs(rotationDeg) <= 5
            ? 500
            : (count < 9 || !wideSpread ? 60 : 120);
        return anchor.HasValue && center.DistanceTo(anchor.Value) > maxStep * blockScale ? default : center;
    }

    public static Point2f KnnMatchLocal(
        this Feature2D feature2D,
        KeyPointFeatureBlock[][] splitBlocks,
        Mat trainDescriptors,
        Size trainImageSize,
        Rect searchRect,
        Mat queryMat,
        Mat? queryMatMask = null,
        int expandCells = 2)
    {
        if (splitBlocks.Length == 0 || splitBlocks[0].Length == 0)
        {
            return default;
        }

        try
        {
            var (rowStart, rowEnd, colStart, colEnd) = KeyPointFeatureBlockHelper.GetCellRange(
                trainImageSize,
                splitBlocks.Length,
                splitBlocks[0].Length,
                searchRect);
            var mergedBlock = KeyPointFeatureBlockHelper.MergeFeaturesInRange(
                splitBlocks,
                trainDescriptors,
                rowStart - expandCells,
                rowEnd + expandCells,
                colStart - expandCells,
                colEnd + expandCells);
            var descriptors = mergedBlock.Descriptor;
            if (mergedBlock.KeyPointArray.Length == 0 || descriptors == null || descriptors.Empty())
            {
                descriptors?.Dispose();
                return default;
            }

            using (descriptors)
            {
                return feature2D.KnnMatch(mergedBlock.KeyPointArray, descriptors, queryMat, queryMatMask);
            }
        }
        catch
        {
            return default;
        }
    }

    public static Point2f[] KnnMatchCorners(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased)
    {
        SpeedTimer speedTimer = new();
        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");
        if (queryKeyPoints.Length == 0 || queryDescriptors.Empty())
        {
            // 查询图未检测到任何特征点时，空描述子会让 knnMatch 抛出 OpenCVException（type=0），直接按匹配失败处理
            return [];
        }

        var matches = GetMatcher(matcherType).KnnMatch(queryDescriptors, trainDescriptors, k: 2);
        speedTimer.Record("FlannMatch");

        // 应用比例测试来过滤匹配点
        List<DMatch> goodMatches = [];
        foreach (var match in matches)
        {
            if (match.Length == 2 && match[0].Distance < 0.75 * match[1].Distance)
            {
                goodMatches.Add(match[0]);
            }
        }

        if (goodMatches.Count < 7)
        {
            return [];
        }

        // 获取匹配点的坐标
        var srcPts = goodMatches.Select(m => queryKeyPoints[m.QueryIdx].Pt).ToArray();
        var dstPts = goodMatches.Select(m => trainKeyPoints[m.TrainIdx].Pt).ToArray();

        speedTimer.Record("GetGoodMatchPoints");

        // 使用RANSAC找到变换矩阵
        var mask = new Mat();
        var hMat = Cv2.FindHomography(srcPts.ToList().ToPoint2d(), dstPts.ToList().ToPoint2d(), HomographyMethods.Ransac, 3.0, mask);
        if (hMat.Empty())
        {
            return [];
        }

        speedTimer.Record("FindHomography");

        // 返回四个角点
        var objCorners = new Point2f[4];
        objCorners[0] = new Point2f(0, 0);
        objCorners[1] = new Point2f(0, queryMat.Rows);
        objCorners[2] = new Point2f(queryMat.Cols, queryMat.Rows);
        objCorners[3] = new Point2f(queryMat.Cols, 0);

        var sceneCorners = Cv2.PerspectiveTransform(objCorners, hMat);
        speedTimer.Record("PerspectiveTransform");
        speedTimer.DebugPrint();
        return sceneCorners;
    }

    public static Rect KnnMatchRect(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null)
    {
        var corners = KnnMatchCorners(feature2D, trainKeyPoints, trainDescriptors, queryMat, queryMatMask);
        if (corners.Length == 0)
        {
            return default;
        }

        return Cv2.BoundingRect(corners);
    }

    #endregion Knn匹配
}
