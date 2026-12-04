using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using WinRT;

namespace DukeApp.Core;

/// <summary>
/// 按进程抓游戏窗口（Windows Graphics Capture）。
/// 抓到的图只有客户区，和窗口位置、遮挡、是否全屏都无关，宽高就是游戏渲染分辨率。
/// </summary>
public sealed class GameCapture : IDisposable
{
    public const string DefaultProcess = "ZenlessZoneZero";

    public static GameCapture Shared { get; } = new();

    private static readonly Guid GraphicsCaptureItemGuid =
        new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion,
        out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
    }

    private readonly object _lock = new();
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private IDirect3DDevice? _device;
    private Mat? _latest;
    private int _width;
    private int _height;
    private long _frames;
    private bool _started;

    /// <summary>抓到的最后一帧（调用方负责 Dispose）。</summary>
    public Mat? TryGrab()
    {
        EnsureStarted();
        lock (_lock)
        {
            if (_latest is null || _latest.Empty()) return null;
            var copy = _latest.Clone();
            _latest.Dispose();
            _latest = null;
            return copy;
        }
    }

    public bool IsReady => _started;

    public string LastError { get; private set; } = "";

    /// <summary>让设置页能主动探一下当前有没有抓到游戏。</summary>
    public void TryStart() => EnsureStarted();

    /// <summary>给界面显示的状态文字：连上就报分辨率，没连上报原因。</summary>
    public string Status => _session is null
        ? (LastError.Length > 0 ? LastError : "未连接")
        : $"{_width}×{_height}";

    private void EnsureStarted()
    {
        if (_session is not null) return;

        var hwnd = FindWindow(DefaultProcess);
        if (hwnd == IntPtr.Zero)
        {
            LastError = "找不到游戏窗口";
            return;
        }

        try
        {
            var item = CreateItem(hwnd);
            if (item is null)
            {
                LastError = "创建捕获项失败";
                return;
            }

            _device ??= CreateDevice();
            if (_device is null)
            {
                LastError = "创建 D3D 设备失败";
                return;
            }

            _width = item.Size.Width;
            _height = item.Size.Height;
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            _pool.FrameArrived += OnFrameArrived;
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = false;
            _session.StartCapture();
            _started = true;
            LastError = "";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Stop();
        }
    }

    /// <summary>游戏的渲染分辨率；还没抓到帧时是 0。</summary>
    public (int Width, int Height) GameSize => (_width, _height);

    public long FrameCount => _frames;

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = (Direct3D11CaptureFrame)args;
        {
            var size = frame.ContentSize;
            if (size.Width != _width || size.Height != _height)
            {
                _width = size.Width;
                _height = size.Height;
                try
                {
                    sender.Recreate(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                }
                catch
                {
                    // 窗口在拖动/最小化时 recreate 可能失败，下一帧再说
                }
                return;
            }

            try
            {
                using var bitmap = ToSoftwareBitmap(frame);
                if (bitmap is null) return;
                var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
                using (buffer)
                {
                    var reference = buffer.CreateReference();
                    using (reference)
                    {
                        var access = reference.As<IMemoryBufferByteAccess>();
                        access.GetBuffer(out var data, out var capacity);
                        using var mat = Mat.FromPixelData(_height, _width, MatType.CV_8UC4, data, _width * 4);
                        lock (_lock)
                        {
                            _latest?.Dispose();
                            _latest = mat.Clone();
                            _frames++;
                        }
                    }
                }
            }
            catch
            {
                // 单帧失败忽略
            }
        }
    }

    private static SoftwareBitmap? ToSoftwareBitmap(Direct3D11CaptureFrame frame)
    {
        var task = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
        return task.GetAwaiter().GetResult();
    }

    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr buffer, out uint capacity);
    }

    private static GraphicsCaptureItem? CreateItem(IntPtr hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemGuid;
        var ptr = interop.CreateForWindow(hwnd, ref iid);
        return ptr == IntPtr.Zero ? null : Marshal.GetObjectForIUnknown(ptr).As<GraphicsCaptureItem>();
    }

    private static IDirect3DDevice? CreateDevice()
    {
        var result = D3D11CreateDevice(
            IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x0020 /* BGRA */,
            IntPtr.Zero, 0, 7 /* SDK_VERSION */, out var device, out _, out var context);
        if (result != 0 || device == IntPtr.Zero) return null;

        try
        {
            var dxgi = Marshal.GetObjectForIUnknown(device);
            var dxgiPtr = Marshal.GetComInterfaceForObject(dxgi, typeof(object));
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgiPtr, out var graphics) != 0)
                return null;
            return Marshal.GetObjectForIUnknown(graphics).As<IDirect3DDevice>();
        }
        finally
        {
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }

    /// <summary>找进程主窗口：同一 PID 下客户区面积最大的可见窗口。</summary>
    private static IntPtr FindWindow(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            try
            {
                var best = IntPtr.Zero;
                long bestArea = 0;
                var pid = (uint)process.Id;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out var owner);
                    if (owner != pid || !IsWindowVisible(hwnd)) return true;
                    if (!GetClientRect(hwnd, out var rect)) return true;
                    var area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
                    if (area <= bestArea) return true;
                    bestArea = area;
                    best = hwnd;
                    return true;
                }, IntPtr.Zero);

                if (best != IntPtr.Zero) return best;
            }
            catch
            {
                // 权限不足时忽略这个进程
            }
            finally
            {
                process.Dispose();
            }
        }
        return IntPtr.Zero;
    }

    private void Stop()
    {
        try
        {
            _session?.Dispose();
        }
        catch
        {
        }
        try
        {
            _pool?.Dispose();
        }
        catch
        {
        }
        _session = null;
        _pool = null;
        _started = false;
    }

    public void Dispose()
    {
        Stop();
        lock (_lock)
        {
            _latest?.Dispose();
            _latest = null;
        }
    }
}
