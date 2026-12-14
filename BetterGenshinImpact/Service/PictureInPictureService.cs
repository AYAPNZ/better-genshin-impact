using System.Threading;
using System.Windows.Threading;
using BetterGenshinImpact.View.Windows;
using OpenCvSharp;
using System;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoSkip;

namespace BetterGenshinImpact.Service;

public static class PictureInPictureService
{
    private static PictureInPictureWindow? _window;
    private static readonly object QueueLock = new();
    private static volatile bool _manualClosed;
    // 已显示或已排队显示。隐藏时立即清零，避免每帧重复投递。
    private static bool _windowActive;

    public static bool IsManuallyClosed => _manualClosed;

    private static void DisposeFrame(ref Mat? mat) => Interlocked.Exchange(ref mat, null)?.Dispose();

    public static void Update(Mat frame)
    {
        if (_manualClosed) return;
        lock (QueueLock)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (_manualClosed || dispatcher == null || dispatcher.HasShutdownStarted) return;

            Mat? copy = TaskContext.Instance().Config.AutoSkipConfig.PictureInPictureSourceType == nameof(PictureSourceType.TriggerDispatcher)
                ? frame.Clone() : null;
            var wasActive = _windowActive;
            _windowActive = true;
            try
            {
                var operation = dispatcher.BeginInvoke(new Action(() =>
                {
                    var frameToShow = Interlocked.Exchange(ref copy, null);
                    try
                    {
                        lock (QueueLock)
                        {
                            if (!_windowActive || _manualClosed) return;
                        }

                        EnsureWindow();
                        var window = _window;
                        if (window == null) return;
                        if (!window.IsVisible) window.Show();
                        window.SetFrame(frameToShow);
                        frameToShow = null; // SetFrame 接管并释放
                    }
                    finally
                    {
                        if (frameToShow is { IsDisposed: false }) frameToShow.Dispose();
                    }
                }));
                operation.Aborted += (_, _) => DisposeFrame(ref copy);
                if (operation.Status == DispatcherOperationStatus.Aborted)
                {
                    _windowActive = wasActive;
                    DisposeFrame(ref copy);
                }
            }
            catch
            {
                _windowActive = wasActive;
                DisposeFrame(ref copy);
                throw;
            }
        }
    }

    public static void Hide(bool resetManual = false)
    {
        lock (QueueLock)
        {
            if (resetManual) _manualClosed = false;
            if (!_windowActive) return;
            _windowActive = false;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                lock (QueueLock)
                {
                    if (_windowActive) return;
                }
                if (_window?.IsVisible == true) _window.Hide();
            }));
        }
    }

    public static void ResetManualClose()
    {
        lock (QueueLock) _manualClosed = false;
    }

    private static void EnsureWindow()
    {
        if (_window != null)
        {
            return;
        }

        _window = new PictureInPictureWindow();
        _window.ClosedByUser += () =>
        {
            lock (QueueLock)
            {
                _manualClosed = true;
                _windowActive = false;
            }
        };
        _window.Closed += (_, _) =>
        {
            lock (QueueLock)
            {
                _window = null;
                _windowActive = false;
            }
        };
    }
}
