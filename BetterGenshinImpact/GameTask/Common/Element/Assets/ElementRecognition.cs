using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Model;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Element.Assets;

public static class ElementRecognition
{
    public static RecognitionObject Get(string objectName, Region region)
    {
        return RecognitionAssets.Get(@"Common\Element", objectName, region);
    }

    public static RecognitionObject Get(string objectName, int captureWidth, int captureHeight)
    {
        return RecognitionAssets.Get(@"Common\Element", objectName, captureWidth, captureHeight);
    }

    public static RecognitionObject Get(string objectName)
    {
        return RecognitionAssets.Get(@"Common\Element", objectName);
    }

    private static readonly Dictionary<(int Width, int Height), RecognitionObject> ChatBackButtons = new();

    public static RecognitionObject GetChatBackButton()
    {
        var size = TaskContext.Instance().SystemInfo.ScaleMax1080PCaptureRect;
        return GetChatBackButton(size.Width, size.Height);
    }

    public static RecognitionObject GetChatBackButton(Region region) => GetChatBackButton(region.Width, region.Height);

    private static RecognitionObject GetChatBackButton(int width, int height)
    {
        lock (ChatBackButtons)
        {
            if (ChatBackButtons.TryGetValue((width, height), out var cached)) return cached;
            var scale = Math.Min(width / 1920d, height / 1080d);
            var template = GameTaskManager.LoadAssetImage("UseRedeemCode", "esc_return_button.png", 1920, 1080);
            return ChatBackButtons[(width, height)] = new RecognitionObject
            {
                Name = "ChatBackButton",
                RecognitionType = RecognitionTypes.TemplateMatch,
                TemplateImageMat = GameTaskManager.ResizeAsset(template, scale),
                RegionOfInterest = new Rect(0, 0, Math.Min(width, (int)(220 * scale)), Math.Min(height, (int)(160 * scale))),
                Threshold = 0.72,
                DrawOnWindow = false
            }.InitTemplate();
        }
    }

    public static IReadOnlyList<RecognitionObject> GetIndexList(Region region)
    {
        return
        [
            Get("Index1", region),
            Get("Index2", region),
            Get("Index3", region),
            Get("Index4", region),
        ];
    }
}
