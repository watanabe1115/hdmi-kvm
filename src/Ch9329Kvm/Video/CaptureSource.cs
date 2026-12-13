using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Ch9329Kvm.Video;

/// <summary>
/// キャプチャボードの映像を Windows MediaCapture で取り込み、最新フレーム（BGRA）を保持する。
/// OpenCV（MSMF / DirectShow）ではこの環境で取り込みを開始できなかったため、カメラアプリと同じ API を使う。
/// </summary>
public sealed class CaptureSource : IAsyncDisposable
{
    const string CaptureVid = "VID_345F"; // MS2130 系キャプチャボード

    MediaCapture? _capture;
    MediaFrameReader? _reader;
    readonly object _lock = new();
    byte[] _back = [];  // 取り込みスレッドが書く
    byte[] _front = []; // UI が読む
    bool _hasNew;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public string Status { get; private set; } = "映像: 接続中…";

    /// <summary>新しいフレームが届いた（取り込みスレッドから呼ばれる）。</summary>
    public event Action? FrameArrived;

    public async Task StartAsync(int width = 1920, int height = 1080, int maxFps = 60)
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        var dev = devices.FirstOrDefault(d => d.Id.Contains(CaptureVid, StringComparison.OrdinalIgnoreCase));
        if (dev == null)
        {
            Status = "映像なし: キャプチャボードが見つかりません";
            return;
        }

        _capture = new MediaCapture();
        await _capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            VideoDeviceId = dev.Id,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            SharingMode = MediaCaptureSharingMode.ExclusiveControl,
        });

        var source = _capture.FrameSources.Values.First(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
        var format = source.SupportedFormats
            .Where(f => f.VideoFormat.Width == width && f.VideoFormat.Height == height && f.Subtype == "NV12")
            .Select(f => (f, fps: f.FrameRate.Numerator / (double)Math.Max(1, f.FrameRate.Denominator)))
            .Where(x => x.fps <= maxFps + 0.5)
            .OrderByDescending(x => x.fps)
            .Select(x => x.f)
            .FirstOrDefault();
        if (format != null) await source.SetFormatAsync(format);

        // BGRA への変換はリーダー側に任せる（自前で変換するより速い）
        _reader = await _capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        _reader.FrameArrived += OnFrameArrived;
        var started = await _reader.StartAsync();
        var cur = source.CurrentFormat;
        double fps = cur.FrameRate.Numerator / (double)Math.Max(1, cur.FrameRate.Denominator);
        Status = started == MediaFrameReaderStartStatus.Success
            ? $"映像: {cur.VideoFormat.Width}x{cur.VideoFormat.Height} {fps:0}fps"
            : $"映像なし: 開始できません ({started})";
    }

    void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var frame = sender.TryAcquireLatestFrame();
        var bmp = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (bmp == null) return;
        using (bmp)
        {
            SoftwareBitmap bgra = bmp.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                ? bmp
                : SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            int size = bgra.PixelWidth * bgra.PixelHeight * 4;
            if (_back.Length != size) _back = new byte[size];
            bgra.CopyToBuffer(_back.AsBuffer());
            lock (_lock)
            {
                Width = bgra.PixelWidth;
                Height = bgra.PixelHeight;
                (_back, _front) = (_front, _back);
                _hasNew = true;
            }
            if (!ReferenceEquals(bgra, bmp)) bgra.Dispose();
        }
        FrameArrived?.Invoke();
    }

    /// <summary>新しいフレームがあれば copy に渡して true を返す（UI スレッドから呼ぶ）。</summary>
    public bool TryReadLatest(Action<byte[], int, int> copy)
    {
        lock (_lock)
        {
            if (!_hasNew) return false;
            _hasNew = false;
            copy(_front, Width, Height);
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_reader != null)
        {
            _reader.FrameArrived -= OnFrameArrived;
            await _reader.StopAsync();
            _reader.Dispose();
        }
        _capture?.Dispose();
    }
}
