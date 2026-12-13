using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using Microsoft.Win32;

namespace Ch9329Kvm.Device;

/// <summary>CH9329（シリアル → USB キーボード/マウス）のプロトコル実装。スレッドセーフではない。</summary>
public sealed class Ch9329 : IDisposable
{
    public const int AbsMax = 4095; // 絶対座標の最大値（相手画面の右端・下端）

    public const byte ModCtrl = 0x01, ModShift = 0x02, ModAlt = 0x04, ModWin = 0x08;
    public const byte BtnLeft = 0x01, BtnRight = 0x02, BtnMiddle = 0x04;

    const byte CmdGetInfo = 0x01, CmdKeyboard = 0x02, CmdMouseAbs = 0x04;
    static readonly byte[] Head = [0x57, 0xAB, 0x00];

    readonly SerialPort _port;
    readonly byte[] _rx = new byte[256];

    public string PortName => _port.PortName;

    /// <summary>コマンド間の待ち時間。実測では 0〜50ms で応答エラーなし（Python 版と同じ 10ms を既定にする）。</summary>
    public TimeSpan Gap { get; set; } = TimeSpan.FromMilliseconds(10);

    public Ch9329(string portName, int baud = 9600)
    {
        _port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One) { ReadTimeout = 50, WriteTimeout = 500 };
        _port.Open();
    }

    public void Dispose() => _port.Dispose();

    /// <summary>CH340（VID 1A86 / PID 7523）の COM ポート名を探す。見つからなければ null。</summary>
    public static string? FindPort()
    {
        var present = SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_1A86&PID_7523");
        if (key == null) return null;
        foreach (var inst in key.GetSubKeyNames())
        {
            using var p = key.OpenSubKey($@"{inst}\Device Parameters");
            if (p?.GetValue("PortName") is string name && present.Contains(name)) return name;
        }
        return null;
    }

    public record Info(byte Version, bool UsbConnected, bool NumLock, bool CapsLock, bool ScrollLock);

    public Info GetInfo()
    {
        var d = Send(CmdGetInfo, [], retries: 3);
        return new Info(d[0], d[1] == 1, (d[2] & 1) != 0, (d[2] & 2) != 0, (d[2] & 4) != 0);
    }

    /// <summary>キーボードの押下状態をそのまま送る（keys は押されている HID usage、最大 6 個）。</summary>
    public void KeyboardReport(byte modifiers, IReadOnlyList<byte> keys)
    {
        var data = new byte[8];
        data[0] = modifiers;
        for (int i = 0; i < Math.Min(6, keys.Count); i++) data[2 + i] = keys[i];
        Send(CmdKeyboard, data, retries: 3); // 状態送信なので送り直しても安全
    }

    /// <summary>1 回押して離す。</summary>
    public void Tap(byte usage, byte modifiers = 0)
    {
        KeyboardReport(modifiers, usage == 0 ? [] : [usage]);
        Thread.Sleep(50);
        KeyboardReport(0, []);
    }

    /// <summary>x, y は 0〜AbsMax。位置指定なので、ホイールがなければ送り直しても安全。</summary>
    public void MouseAbs(int x, int y, byte buttons, sbyte wheel = 0)
    {
        x = Math.Clamp(x, 0, AbsMax);
        y = Math.Clamp(y, 0, AbsMax);
        Send(CmdMouseAbs, [0x02, buttons, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8), (byte)wheel],
             retries: wheel == 0 ? 3 : 1);
    }

    byte[] Send(byte cmd, ReadOnlySpan<byte> data, int retries)
    {
        var frame = new byte[Head.Length + 2 + data.Length + 1];
        Head.CopyTo(frame, 0);
        frame[3] = cmd;
        frame[4] = (byte)data.Length;
        data.CopyTo(frame.AsSpan(5));
        frame[^1] = Checksum(frame.AsSpan(0, frame.Length - 1));

        for (int attempt = 1; ; attempt++)
        {
            try { return SendOnce(cmd, frame); }
            catch (IOException) when (attempt < retries) { Thread.Sleep(200); }
        }
    }

    byte[] SendOnce(byte cmd, byte[] frame)
    {
        if (Gap > TimeSpan.Zero) Thread.Sleep(Gap);
        _port.DiscardInBuffer();
        _port.Write(frame, 0, frame.Length);

        // 応答: 57 AB 00 (cmd|0x80) LEN DATA... SUM
        // 途中で切れたフレームが混ざることがあるので、チェックサムが合う期待コマンドの応答まで読み進める
        var buf = new List<byte>(64);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1000)
        {
            try
            {
                int n = _port.Read(_rx, 0, _rx.Length);
                buf.AddRange(_rx.AsSpan(0, n));
            }
            catch (TimeoutException) { }

            while (true)
            {
                int i = IndexOfHead(buf);
                if (i < 0 || buf.Count < i + 5) break;
                int end = i + 5 + buf[i + 4] + 1;
                if (buf.Count < end) break;
                var f = buf.GetRange(i, end - i).ToArray();
                if (Checksum(f.AsSpan(0, f.Length - 1)) == f[^1])
                {
                    if (f[3] == (cmd | 0x80)) return f[5..^1];
                    if (f[3] == (cmd | 0xC0)) throw new IOException($"エラー応答: code=0x{f[5]:X2}");
                    buf.RemoveRange(0, end);
                }
                else
                {
                    buf.RemoveRange(0, i + 2); // 壊れたフレームを読み飛ばす
                }
            }
        }
        throw new IOException($"応答なし/不正: {Convert.ToHexString(buf.ToArray())}");
    }

    static int IndexOfHead(List<byte> buf)
    {
        for (int i = 0; i + 2 < buf.Count; i++)
            if (buf[i] == Head[0] && buf[i + 1] == Head[1] && buf[i + 2] == Head[2]) return i;
        return -1;
    }

    static byte Checksum(ReadOnlySpan<byte> s)
    {
        int sum = 0;
        foreach (var b in s) sum += b;
        return (byte)sum;
    }
}
