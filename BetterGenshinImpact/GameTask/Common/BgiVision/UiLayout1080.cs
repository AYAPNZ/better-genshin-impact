using System;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.BgiVision;

internal readonly struct UiLayout1080
{
    private readonly int _width;
    private readonly int _height;
    public double Scale { get; }
    private double Left => (_width - 1920 * Scale) / 2;
    private double Top => (_height - 1080 * Scale) / 2;

    public UiLayout1080(ImageRegion region)
    {
        _width = region.Width;
        _height = region.Height;
        Scale = Math.Min(_width / 1920d, _height / 1080d);
    }

    public int CanvasWidth => Length(1920);
    public int CanvasHeight => Length(1080);
    public int Length(int value) => (int)Math.Round(value * Scale);

    public Rect TopLeft(int w, int h) =>
        new Rect(0, 0, Length(w), Length(h)).ClampTo(_width, _height);

    public Rect Center(int x, int y, int w, int h) =>
        new Rect((int)Math.Round(Left + x * Scale), (int)Math.Round(Top + y * Scale),
            Length(w), Length(h)).ClampTo(_width, _height);

    // 资源 ROI 已按有效画布缩放。
    public Rect FromCanvas(Rect roi) =>
        new Rect((int)Math.Round(Left + roi.X), (int)Math.Round(Top + roi.Y),
            roi.Width, roi.Height).ClampTo(_width, _height);

    public Rect BottomCenter(int x, int y, int w, int h) =>
        new Rect((int)Math.Round(Left + x * Scale), (int)Math.Round(_height - (1080 - y) * Scale),
            Length(w), Length(h)).ClampTo(_width, _height);

    public Point BottomCenter(int x, int y) =>
        new(Math.Clamp((int)Math.Round(Left + x * Scale), 0, Math.Max(0, _width - 1)),
            Math.Clamp((int)Math.Round(_height - (1080 - y) * Scale), 0, Math.Max(0, _height - 1)));
}
