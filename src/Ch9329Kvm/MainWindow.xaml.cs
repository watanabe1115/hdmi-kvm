using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ch9329Kvm.Device;
using Ch9329Kvm.Input;
using Ch9329Kvm.Video;

namespace Ch9329Kvm;

public partial class MainWindow : Window
{
    Ch9329? _device;
    CommandQueue? _queue;
    KeyboardHook? _hook;
    readonly CaptureSource _video = new();
    WriteableBitmap _bitmap = new(1920, 1080, 96, 96, PixelFormats.Bgr32, null);
    int _renderPending;

    byte _modifiers;
    readonly List<byte> _keys = []; // 押されている HID usage（押した順）
    byte _buttons;
    (int X, int Y) _lastPos = (Ch9329.AbsMax / 2, Ch9329.AbsMax / 2);

    public MainWindow()
    {
        InitializeComponent();
        Screen.Source = _bitmap;
        Loaded += OnLoaded;
        Activated += (_, _) => UpdateCapture();
        Deactivated += (_, _) => { UpdateCapture(); ReleaseAll(); };
        Closing += OnClosing;
        new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
                            (_, _) => UpdateStatus(), Dispatcher).Start();
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ConnectDevice();
        _hook = new KeyboardHook(OnHookKey);
        UpdateCapture();

        _video.FrameArrived += () =>
        {
            // 描画が追いついていないときは溜めずに最新だけ描く
            if (Interlocked.Exchange(ref _renderPending, 1) == 0)
                Dispatcher.BeginInvoke(RenderFrame, DispatcherPriority.Render);
        };
        try { await _video.StartAsync(); }
        catch (Exception ex) { Placeholder.Text = $"映像を開始できません: {ex.Message}"; }
        UpdateStatus();
    }

    void ConnectDevice()
    {
        var port = Ch9329.FindPort();
        if (port == null) return;
        try
        {
            _device = new Ch9329(port);
            if (!_device.GetInfo().UsbConnected)
                MessageBox.Show(this, "相手 PC に USB-A 側が認識されていません。操作は届きません。", Title);
            _queue = new CommandQueue(_device);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _device?.Dispose();
            _device = null;
            MessageBox.Show(this, $"{port} を開けません。ほかのアプリが使用中でないか確認してください。\n\n{ex.Message}", Title);
        }
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _hook?.Dispose();
        ReleaseAll();
        _queue?.Dispose(); // 解放を送り切ってから閉じる
        _device?.Dispose();
        _ = _video.DisposeAsync();
    }

    // ---- 映像 ----
    void RenderFrame()
    {
        Interlocked.Exchange(ref _renderPending, 0);
        _video.TryReadLatest((pixels, w, h) =>
        {
            if (_bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                Screen.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
            Placeholder.Visibility = Visibility.Collapsed;
        });
    }

    void UpdateStatus()
    {
        var dev = _device == null ? "CH9329 未接続" : _queue?.LastError is { } err ? $"送信エラー: {err}" : $"{_device.PortName} 接続中";
        var keys = _hook?.IsCapturing == true ? " / キー取り込み中" : "";
        StatusText.Text = $"{dev} / {_video.Status}{keys}";
        StatusText.Foreground = _device != null && _queue?.LastError == null
            ? new SolidColorBrush(Color.FromRgb(0x8f, 0xd1, 0x8f))
            : new SolidColorBrush(Color.FromRgb(0xe0, 0x6c, 0x5c));
    }

    // ---- マウス ----
    (int X, int Y) ToAbs(MouseEventArgs e)
    {
        var p = e.GetPosition(Screen);
        double w = Math.Max(1, Screen.ActualWidth), h = Math.Max(1, Screen.ActualHeight);
        return ((int)(Math.Clamp(p.X / w, 0, 1) * Ch9329.AbsMax), (int)(Math.Clamp(p.Y / h, 0, 1) * Ch9329.AbsMax));
    }

    void Screen_MouseMove(object sender, MouseEventArgs e)
    {
        _lastPos = ToAbs(e);
        _queue?.MoveTo(_lastPos.X, _lastPos.Y, _buttons);
    }

    static byte ButtonBit(MouseButton b) => b switch
    {
        MouseButton.Left => Ch9329.BtnLeft,
        MouseButton.Right => Ch9329.BtnRight,
        MouseButton.Middle => Ch9329.BtnMiddle,
        _ => 0,
    };

    void Screen_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Screen.CaptureMouse(); // 映像の外までドラッグしても離した通知を受け取る
        _lastPos = ToAbs(e);
        _buttons |= ButtonBit(e.ChangedButton);
        SendMouse(0);
    }

    void Screen_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _lastPos = ToAbs(e);
        _buttons &= (byte)~ButtonBit(e.ChangedButton);
        if (_buttons == 0) Screen.ReleaseMouseCapture();
        SendMouse(0);
    }

    void Screen_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        int step = e.Delta / 120;
        if (step == 0) step = Math.Sign(e.Delta);
        SendMouse((sbyte)Math.Clamp(step, -127, 127));
    }

    void SendMouse(sbyte wheel)
    {
        var (x, y, b) = (_lastPos.X, _lastPos.Y, _buttons);
        _queue?.Enqueue(d => d.MouseAbs(x, y, b, wheel));
    }

    // ---- キーボード ----
    void UpdateCapture()
    {
        if (_hook != null) _hook.IsCapturing = IsActive && CaptureKeys.IsChecked == true && _queue != null;
        UpdateStatus();
    }

    void OnHookKey(int vk, int scanCode, bool extended, bool down)
    {
        byte bit = KeyMap.ModifierBit(vk);
        if (bit != 0)
        {
            byte next = down ? (byte)(_modifiers | bit) : (byte)(_modifiers & ~bit);
            if (next != _modifiers)
            {
                _modifiers = next;
                SendKeys();
            }
            return;
        }

        byte usage = KeyMap.ToUsage(vk, scanCode, extended);
        if (usage == 0) return;
        if (KeyMap.IsTapOnly(usage))
        {
            if (down) Tap(usage, _modifiers);
            return;
        }
        if (down && !_keys.Contains(usage)) // 押しっぱなしの自動リピートは相手側に任せる
        {
            _keys.Add(usage);
            SendKeys();
        }
        else if (!down && _keys.Remove(usage))
        {
            SendKeys();
        }
    }

    void SendKeys()
    {
        var (mod, keys) = (_modifiers, _keys.ToArray());
        _queue?.Enqueue(d => d.KeyboardReport(mod, keys));
    }

    void Tap(byte usage, byte modifiers = 0) => _queue?.Enqueue(d => d.Tap(usage, modifiers));

    void ReleaseAll()
    {
        _modifiers = 0;
        _keys.Clear();
        SendKeys();
        if (_buttons != 0)
        {
            _buttons = 0;
            Screen.ReleaseMouseCapture();
            SendMouse(0);
        }
    }

    void CaptureKeys_Click(object sender, RoutedEventArgs e) => UpdateCapture();
    void CtrlAltDel_Click(object sender, RoutedEventArgs e) => Tap(KeyMap.Delete, Ch9329.ModCtrl | Ch9329.ModAlt);
    void ReleaseAll_Click(object sender, RoutedEventArgs e) => ReleaseAll();
}
