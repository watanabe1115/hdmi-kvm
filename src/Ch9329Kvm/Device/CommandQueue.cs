using System.IO;

namespace Ch9329Kvm.Device;

/// <summary>
/// CH9329 への送信を 1 本のスレッドにまとめる。
/// キー・クリックなど順序が大事なものはキューで順番に送り、マウス移動は最新位置だけ送る。
/// </summary>
public sealed class CommandQueue : IDisposable
{
    readonly Ch9329 _dev;
    readonly Queue<Action<Ch9329>> _queue = new();
    readonly Thread _thread;
    (int X, int Y, byte Buttons)? _pendingMove;
    bool _stopped;

    public string? LastError { get; private set; }

    public CommandQueue(Ch9329 dev)
    {
        _dev = dev;
        _thread = new Thread(Run) { IsBackground = true, Name = "CH9329 sender" };
        _thread.Start();
    }

    public void Enqueue(Action<Ch9329> action)
    {
        lock (_queue)
        {
            _queue.Enqueue(action);
            Monitor.Pulse(_queue);
        }
    }

    public void MoveTo(int x, int y, byte buttons)
    {
        lock (_queue)
        {
            _pendingMove = (x, y, buttons);
            Monitor.Pulse(_queue);
        }
    }

    /// <summary>キューに積んだものを送り切ってから止める。</summary>
    public void Dispose()
    {
        lock (_queue)
        {
            _stopped = true;
            Monitor.Pulse(_queue);
        }
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    void Run()
    {
        while (true)
        {
            Action<Ch9329> action;
            lock (_queue)
            {
                while (_queue.Count == 0 && _pendingMove == null && !_stopped) Monitor.Wait(_queue);
                if (_queue.Count > 0)
                {
                    action = _queue.Dequeue();
                }
                else if (_pendingMove is { } m)
                {
                    _pendingMove = null;
                    action = d => d.MouseAbs(m.X, m.Y, m.Buttons);
                }
                else
                {
                    return; // 停止要求で、送るものも残っていない
                }
            }
            try
            {
                action(_dev);
                LastError = null;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException)
            {
                LastError = e.Message;
            }
        }
    }
}
