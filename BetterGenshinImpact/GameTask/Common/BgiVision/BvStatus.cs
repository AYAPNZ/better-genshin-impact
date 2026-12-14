using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Localization;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;


namespace BetterGenshinImpact.GameTask.Common.BgiVision;

public enum GameUiCategory
{
    Unknown,
    Main,
    Talk,
    BigMap
}

public static partial class Bv
{
    public static GameUiCategory WhichGameUi()
    {
        using var region = TaskControl.CaptureToRectArea();
        return WhichGameUi(region);
    }

    public static GameUiCategory WhichGameUi(ImageRegion region)
    {
        if (IsInTalkUi(region))
        {
            return GameUiCategory.Talk;
        }

        if (IsInBigMapUi(region))
        {
            return GameUiCategory.BigMap;
        }

        if (IsInMainUi(region))
        {
            return GameUiCategory.Main;
        }

        return GameUiCategory.Unknown;
    }

    public static GameUiCategory WhichGameUiForTriggers(ImageRegion region)
    {
        if (IsInTalkUi(region))
        {
            return GameUiCategory.Talk;
        }

        if (IsInBigMapUi(region))
        {
            return GameUiCategory.BigMap;
        }

        return GameUiCategory.Unknown;
    }


    /// <summary>
    /// 是否在主界面
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInMainUi(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(ElementRecognition.Get("PaimonMenu", captureRa));
        return ra.IsExist() && !IsInRevivePrompt(captureRa);
    }

    /// <summary>
    /// 等待主界面加载完成
    /// </summary>
    /// <param name="ct"></param>
    /// <param name="retryTimes"></param>
    /// <returns></returns>
    public static async Task<bool> WaitForMainUi(CancellationToken ct, int retryTimes = 10)
    {
        for (var i = 0; i < retryTimes; i++)
        {
            await TaskControl.Delay(1000, ct);
            using var ra3 = TaskControl.CaptureToRectArea();
            if (IsInMainUi(ra3))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 是否在秘境中
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInDomain(ImageRegion captureRa)
    {
        using var matchRegion = captureRa.Find(ElementRecognition.Get("InDomain", captureRa));
        if (matchRegion.IsEmpty())
        {
            return false;
        }

        bool IsWhite(int r, int g, int b)
        {
            return (r >= 240 && r <= 255) &&
                   (g >= 240 && g <= 255) &&
                   (b >= 240 && b <= 255);
        }

        // 若全部为白色则视为不在秘境中
        var samplePoints = new[]
        {
            new Point(matchRegion.X + matchRegion.Width / 2, matchRegion.Y + matchRegion.Height / 2),
            new Point(matchRegion.X + matchRegion.Width / 4, matchRegion.Y + matchRegion.Height / 4),
            new Point(matchRegion.X + matchRegion.Width * 3 / 4, matchRegion.Y + matchRegion.Height / 4),
            new Point(matchRegion.X + matchRegion.Width / 4, matchRegion.Y + matchRegion.Height * 3 / 4),
            new Point(matchRegion.X + matchRegion.Width * 3 / 4, matchRegion.Y + matchRegion.Height * 3 / 4)
        };

        bool allWhite = samplePoints.All(pt =>
        {
            var v = ReadBgr(captureRa.SrcMat, pt.X, pt.Y);
            return IsWhite(v.Item2, v.Item1, v.Item0);
        });

        return !allWhite && !IsInRevivePrompt(captureRa);
    }

    /// <summary>
    /// 在任意可以关闭的UI界面（识别关闭按钮）
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInAnyClosableUi(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", captureRa));
        return ra.IsExist();
    }

    /// <summary>
    /// 是否在队伍选择界面
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInPartyViewUi(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(ElementRecognition.Get("PartyBtnChooseView", captureRa));
        return ra.IsExist();
    }

    /// <summary>
    /// 等待队伍选择界面加载完成
    /// </summary>
    /// <param name="ct"></param>
    /// <param name="retryTimes"></param>
    /// <returns></returns>
    public static async Task<bool> WaitForPartyViewUi(CancellationToken ct, int retryTimes = 5)
    {
        return await NewRetry.WaitForAction(() =>
        {
            using var ra = TaskControl.CaptureToRectArea();
            return IsInPartyViewUi(ra);
        }, ct, retryTimes);
    }

    /// <summary>
    /// 是否在大地图界面
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInBigMapUi(ImageRegion captureRa)
    {
        using var scaleRa = captureRa.Find(RecognitionAssets.Get("QuickTeleport", "MapScaleButton", captureRa));
        if (scaleRa.IsExist())
        {
            return true;
        }

        using var settingsRa = captureRa.Find(RecognitionAssets.Get("QuickTeleport", "MapSettingsButton", captureRa));
        return settingsRa.IsExist();
    }

    /// <summary>
    /// 大地图界面是否在地底
    /// 鼠标悬浮在地下图标或者处于切换动画的时候可能会误识别
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool BigMapIsUnderground(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(RecognitionAssets.Get("QuickTeleport", "MapUndergroundSwitchButton", captureRa));
        return ra.IsExist();
    }

    public static double GetBigMapScale(ImageRegion region)
    {
        using var scaleRa = region.Find(RecognitionAssets.Get("QuickTeleport", "MapScaleButton", region));
        if (scaleRa.IsEmpty())
        {
            throw new Exception("当前未处于大地图界面，不能使用GetBigMapScale方法");
        }

        // 原先这里的起止区间和config里写死的值差1
        var start = TaskContext.Instance().Config.TpConfig.ZoomStartY;
        var end = TaskContext.Instance().Config.TpConfig.ZoomEndY;
        var cur = (scaleRa.Y + scaleRa.Height / 2.0) * TaskContext.Instance().SystemInfo.ZoomOutMax1080PRatio; // 转换到1080p坐标系,主要是小于1080p的情况

        return (end * 1.0 - cur) / (end - start);
    }

    public static MotionStatus GetMotionStatus(ImageRegion captureRa)
    {
        using var spaceRa = captureRa.Find(ElementRecognition.Get("SpaceKey", captureRa));
        var spaceExist = spaceRa.IsExist();
        using var xRa = captureRa.Find(ElementRecognition.Get("XKey", captureRa));
        var xExist = xRa.IsExist();
        if (spaceExist)
        {
            return xExist ? MotionStatus.Climb : MotionStatus.Fly;
        }
        else
        {
            return MotionStatus.Normal;
        }
    }

    internal static Vec3b ReadBgr(Mat mat, int x, int y)
    {
        if (mat.Channels() == 3) return mat.At<Vec3b>(y, x);
        var pixel = mat.At<Vec4b>(y, x);
        return new Vec3b(pixel.Item0, pixel.Item1, pixel.Item2);
    }

    private static bool CanSamplePixels(ImageRegion region)
    {
        var mat = region.SrcMat;
        return !mat.IsDisposed && !mat.Empty() && mat.Depth() == MatType.CV_8U
            && mat.Channels() is 3 or 4 && region.Width >= 160 && region.Height >= 90
            && mat.Width == region.Width && mat.Height == region.Height;
    }

    internal static unsafe bool IsPaimonBright(ImageRegion region)
    {
        if (!CanSamplePixels(region)) return false;
        var mat = region.SrcMat;
        var layout = new UiLayout1080(region);
        var channels = mat.Channels();

        (int R, int G, int B) Sum(int x, int y)
        {
            int r = 0, g = 0, b = 0;
            int cx = layout.Length(x), cy = layout.Length(y);
            for (int row = cy - 1; row <= cy + 1; row++)
            {
                var p = (byte*)mat.Ptr(row) + (cx - 1) * channels;
                for (int i = 0; i < 3; i++, p += channels)
                {
                    b += p[0];
                    g += p[1];
                    r += p[2];
                }
            }
            return (r, g, b);
        }

        var crown = Sum(67, 32);
        var shadow = Sum(54, 38);
        var hair = Sum(55, 26);
        GC.KeepAlive(mat);
        return crown.R >= 200 * 9 && crown.G >= 170 * 9 && crown.B >= 115 * 9 && crown.R - crown.B >= 50 * 9
            && shadow.R <= 100 * 9 && shadow.G <= 115 * 9 && shadow.B <= 145 * 9 && shadow.B - shadow.R >= 15 * 9
            && hair.R >= 220 * 9 && hair.G >= 220 * 9 && hair.B >= 220 * 9 && Math.Abs(hair.R - hair.B) <= 25 * 9;
    }

    private static bool TryMatchGreyRoi(ImageRegion region, Rect roi, RecognitionObject asset, out Rect hit)
    {
        hit = default;
        var template = asset.TemplateImageGreyMat;
        roi = roi.ClampTo(region.SrcMat);
        if (template == null || template.IsDisposed || template.Empty()
            || roi.Width < template.Width || roi.Height < template.Height) return false;

        using var crop = region.DeriveCrop(roi);
        var match = MatchTemplateHelper.FindBestMatch(crop.CacheGreyMat, template,
            asset.TemplateMatchMode, asset.MaskMat, asset.Threshold);
        if (match is not { } best) return false;
        hit = new Rect(roi.X + best.Location.X, roi.Y + best.Location.Y, template.Width, template.Height);
        return true;
    }

    private static string ReadModalText(ImageRegion region, Rect rect)
    {
        using var crop = region.DeriveCrop(rect);
        return Regex.Replace(OcrFactory.Paddle.Ocr(crop.SrcMat), @"\s+", "");
    }

    private static readonly ConcurrentDictionary<string, string> ReviveKeywords = new();

    private static bool ContainsRevive(string text)
    {
        if (text.Contains("复苏") || text.Contains("Revive", StringComparison.OrdinalIgnoreCase)) return true;
        var name = ConfigService.Config?.OtherConfig?.GameCultureInfoName;
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (!ReviveKeywords.TryGetValue(name, out var keyword))
        {
            var localizer = App.GetService<IStringLocalizer<BvResxHelper>>();
            if (localizer == null) return false;
            try
            {
                var localized = localizer.WithCultureGet(CultureInfo.GetCultureInfo(name), "复苏");
                if (string.IsNullOrWhiteSpace(localized)) return false;
                keyword = Regex.Replace(localized, @"\s+", "");
                ReviveKeywords.TryAdd(name, keyword);
            }
            catch (CultureNotFoundException)
            {
                return false;
            }
        }
        return text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInRevivePrompt(ImageRegion region) => TryFindSingleReviveConfirm(region, out _);

    internal static bool TryFindSingleReviveConfirm(ImageRegion region, out Rect confirmRect)
    {
        confirmRect = default;
        if (!CanSamplePixels(region)) return false;
        var layout = new UiLayout1080(region);
        var asset = RecognitionAssets.Get("AutoFight", "Confirm", layout.CanvasWidth, layout.CanvasHeight);
        if (!TryMatchGreyRoi(region, layout.Center(900, 720, 220, 140), asset, out var icon)
            || !ContainsRevive(ReadModalText(region, layout.Center(500, 220, 920, 260)))) return false;
        confirmRect = icon;
        return true;
    }

    internal static readonly string[] NetworkDisconnectKeywords =
        ["连接超时", "连接已断开", "网络错误", "无法登录服务器", "连接中断", "重新连接"];

    internal static bool TryDetectNetworkDisconnectModal(ImageRegion region, out Rect confirmRect)
    {
        confirmRect = default;
        if (!CanSamplePixels(region)) return false;
        var layout = new UiLayout1080(region);
        var asset = RecognitionAssets.Get("AutoFight", "Confirm", layout.CanvasWidth, layout.CanvasHeight);
        if (!TryMatchGreyRoi(region, layout.Center(700, 665, 220, 160), asset, out var icon)) return false;
        var text = ReadModalText(region, layout.Center(540, 400, 840, 300));
        if (!NetworkDisconnectKeywords.Any(text.Contains)) return false;
        confirmRect = icon;
        return true;
    }

    public static bool ClickIfInReviveModal(ImageRegion region)
    {
        if (IsPaimonBright(region) || !CanSamplePixels(region)) return false;
        var layout = new UiLayout1080(region);
        var asset = RecognitionAssets.Get("AutoFight", "Confirm", layout.CanvasWidth, layout.CanvasHeight);
        if (!TryMatchGreyRoi(region, layout.BottomCenter(720, 935, 160, 130), asset, out var icon)) return false;

        // 在文字上下的留白处采样，避免笔画遮挡按钮底色。
        var x1 = Math.Clamp(icon.X + layout.Length(55), 0, region.Width - 1);
        var x2 = Math.Clamp(icon.X + layout.Length(95), 0, region.Width - 1);
        var yTop = Math.Clamp(icon.Y + layout.Length(2), 0, region.Height - 1);
        var yBottom = Math.Clamp(icon.Y + icon.Height - layout.Length(2), 0, region.Height - 1);
        int BeigeHit(int x, int y)
        {
            var bg = ReadBgr(region.SrcMat, x, y);
            return bg.Item2 >= 200 && bg.Item1 >= 190 && bg.Item0 >= 175 ? 1 : 0;
        }

        var beigeHits = BeigeHit(x1, yTop) + BeigeHit(x2, yTop) + BeigeHit(x1, yBottom) + BeigeHit(x2, yBottom);
        if (beigeHits < 2) return false;

        var buttonRect = new Rect(icon.X, icon.Y - layout.Length(12), layout.Length(360),
            icon.Height + layout.Length(24)).ClampTo(region.SrcMat);
        if (!ContainsRevive(ReadModalText(region, buttonRect))) return false;
        using var button = region.Derive(buttonRect);
        button.Click();
        return true;
    }

    public static unsafe bool CurrentAvatarIsLowHp(ImageRegion captureRa)
    {
        if (!CanSamplePixels(captureRa)) return false;
        var mat = captureRa.SrcMat;
        var layout = new UiLayout1080(captureRa);
        var channels = mat.Channels();
        static bool Green(int r, int g, int b) => g >= 155 && g - r >= 30 && g - b >= 75;

        try
        {
            var start = layout.BottomCenter(806, 1009);
            var end = layout.BottomCenter(860, 1011);
            var tip = layout.BottomCenter(810, 1010).X;
            int greenHits = 0, redHits = 0;
            bool hasLeftTipRed = false;
            for (int y = start.Y; y <= end.Y; y++)
            {
                var row = (byte*)mat.Ptr(y);
                for (int x = start.X; x <= end.X; x++)
                {
                    var p = row + x * channels;
                    int r = p[2], g = p[1], b = p[0];
                    if (Green(r, g, b) && ++greenHits >= 4) return false;
                    if (r >= 220 && g is >= 55 and <= 125 && b is >= 55 and <= 125 && r - g >= 110 && r - b >= 110)
                    {
                        if (x <= tip) hasLeftTipRed = true;
                        if (++redHits >= 2) return true;
                    }
                }
            }

            // 极低血量可能只剩尖角甚至完全没有红像素，比较空槽与下方背景的色差。
            var below = (byte*)mat.Ptr(layout.BottomCenter(960, 1025).Y);
            int dark = 0, total = 0, trackRG = 0, belowRG = 0;
            for (int wing = 0; wing < 2; wing++)
            {
                int left = layout.BottomCenter(815 + wing * 210, 1009).X;
                int right = layout.BottomCenter(895 + wing * 210, 1011).X;
                for (int y = start.Y; y <= end.Y; y++)
                {
                    var row = (byte*)mat.Ptr(y);
                    for (int x = left; x <= right; x++)
                    {
                        var p = row + x * channels;
                        int r = p[2], g = p[1], b = p[0];
                        // 与第一层重叠的像素只计一次绿点。
                        if (x > end.X && Green(r, g, b) && ++greenHits >= 4) return false;
                        if (Math.Max(r, Math.Max(g, b)) <= 130) dark++;
                        trackRG += r - g;
                        var reference = below + x * channels;
                        belowRG += reference[2] - reference[1];
                        total++;
                    }
                }
            }
            if (dark < total * 0.80) return false;

            var textStart = layout.BottomCenter(895, 1005);
            var textEnd = layout.BottomCenter(1025, 1016);
            int whiteCount = 0;
            for (int y = textStart.Y; y <= textEnd.Y; y++)
            {
                var row = (byte*)mat.Ptr(y);
                for (int x = textStart.X; x <= textEnd.X; x++)
                {
                    var p = row + x * channels;
                    int r = p[2], g = p[1], b = p[0];
                    int min = Math.Min(r, Math.Min(g, b));
                    if (min >= 195 && Math.Max(r, Math.Max(g, b)) - min <= 35) whiteCount++;
                }
            }
            double area = (textEnd.X - textStart.X + 1) * (textEnd.Y - textStart.Y + 1);
            if (whiteCount < 8 || whiteCount / area is < 0.015 or > 0.45) return false;
            double avgTrackRG = (double)trackRG / total, avgBelowRG = (double)belowRG / total;
            return hasLeftTipRed || (avgTrackRG >= 6 && (avgTrackRG - avgBelowRG >= 12 || avgTrackRG >= 18));
        }
        finally
        {
            GC.KeepAlive(mat);
        }
    }

    /// <summary>
    /// 在空月祝福界面
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInBlessingOfTheWelkinMoon(ImageRegion captureRa)
    {
        var ra = captureRa;

        using var girlRa = ra.Find(RecognitionAssets.Get("GameLoading", "GirlMoon", ra));
        if (girlRa.IsExist())
        {
            return true;
        }

        using var moonRa = ra.Find(RecognitionAssets.Get("GameLoading", "WelkinMoon", ra));
        return moonRa.IsExist();
    }

    /// <summary>
    /// 是否在对话界面
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInTalkUi(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(RecognitionAssets.Get("AutoSkip", "DisabledUiButton", captureRa.Width, captureRa.Height));
        return ra.IsExist();
    }

    /// <summary>
    /// 等到对话界面加载完成
    /// </summary>
    /// <param name="ct"></param>
    /// <param name="retryTimes"></param>
    /// <returns></returns>
    public static async Task<bool> WaitAndSkipForTalkUi(CancellationToken ct, int retryTimes = 5)
    {
        return await NewRetry.WaitForAction(() =>
        {
            using var ra = TaskControl.CaptureToRectArea();
            return IsInTalkUi(ra);
        }, ct, retryTimes, 500);
    }

    /// <summary>
    /// 是否存在提示框/确认框
    /// 黑白款都能识别
    /// </summary>
    /// <param name="captureRa"></param>
    /// <returns></returns>
    public static bool IsInPromptDialog(ImageRegion captureRa)
    {
        using var ra = captureRa.Find(ElementRecognition.Get("PromptDialogLeftBottomStar", captureRa));
        return ra.IsExist();
    }
    
    
        
    /// <summary>
    /// 通过 OCR 识别当前角色的 UID
    /// </summary>
    /// <returns>UID 数字，如果识别失败则返回 0</returns>
    public static int Uid()
    {
        try
        {
            var x = 1683;
            var y = 1051;
            var width = 234;
            var height = 28;
            var scale = TaskContext.Instance().SystemInfo.AssetScale;
            
            x = (int)Math.Round(x * scale);
            y = (int)Math.Round(y * scale);
            width = (int)Math.Round(width * scale);
            height = (int)Math.Round(height * scale);
            
            using var region = TaskControl.CaptureToRectArea();
            var recognitionObjectOcr = RecognitionObject.Ocr(x, y, width, height);
            var res = region.Find(recognitionObjectOcr);
            if (res?.Text == null) return 0;
            var matches = Regex.Matches(res.Text, @"\d+");
            if (matches.Count == 0) return 0;
            var numberStr = string.Join("", matches.Select(m => m.Value));
            return int.TryParse(numberStr, out var uid) ? uid : 0;
        }
        catch (Exception e)
        {
            TaskControl.Logger.LogError(e, "OCR 识别 UID 异常");
            return 0;
        }
    }
}

public enum MotionStatus
{
    Normal, // 正常
    Fly, // 飞行
    Climb, // 攀爬
}
