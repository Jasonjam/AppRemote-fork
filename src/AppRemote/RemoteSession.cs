using AppRemote.Capture;
using AppRemote.Windows;

namespace AppRemote;

internal sealed record CapturedFrame(byte[] Jpeg, int Width, int Height, long Sequence);

internal sealed class RemoteSession : IDisposable
{
    private readonly object _gate = new();
    private readonly TaskbarVisibility _taskbarVisibility = new();
    private bool _hideTaskbar;
    private WindowCapture? _capture;
    private WindowEntry? _window;
    private CapturedFrame? _frame;
    private long _sequence;
    private bool _videoActive;
    private bool _clientConnected;

    public event Action? Changed;
    public event Action<string>? CaptureFaulted;
    public event Action<string?>? TaskbarVisibilityChanged;
    public event Action<byte[], int, int>? RawFrameReady;

    public WindowEntry? Selected
    {
        get { lock (_gate) return _window; }
    }

    public CapturedFrame? LatestFrame
    {
        get { lock (_gate) return _frame; }
    }

    public void Select(WindowEntry entry, bool activate = true)
    {
        if (!NativeWindows.IsSameWindow(entry)) throw new InvalidOperationException("The window has closed.");
        WindowCapture? next = null;
        WindowCapture? previous;
        lock (_gate)
        {
            try
            {
                if (_clientConnected) next = CreateCapture(entry);
            }
            catch
            {
                ApplyTaskbarPreference();
                throw;
            }
            previous = _capture;
            _capture = next;
            _window = entry;
            _frame = null;
            ApplyTaskbarPreference();
        }
        previous?.Dispose();
        Changed?.Invoke();
        if (activate) NativeWindows.Activate(entry.Handle);
    }

    public void Stop()
    {
        WindowCapture? capture;
        lock (_gate)
        {
            capture = _capture;
            if (capture is null && _window is null) return;
            _capture = null;
            _window = null;
            _frame = null;
            ApplyTaskbarPreference();
        }
        capture?.Dispose();
        Changed?.Invoke();
    }

    public void SetClientConnected(bool connected)
    {
        WindowCapture? previous;
        string? fault = null;
        var selectionLost = false;
        lock (_gate)
        {
            if (_clientConnected == connected) return;
            _clientConnected = connected;
            previous = _capture;
            _capture = null;
            _frame = null;
            if (connected && _window is { } entry)
            {
                try
                {
                    if (!NativeWindows.IsSameWindow(entry)) throw new InvalidOperationException("The window has closed.");
                    _capture = CreateCapture(entry);
                }
                catch (Exception ex)
                {
                    fault = ex.Message;
                    // Keep a valid selection when capture initialization fails.
                    if (!NativeWindows.IsSameWindow(entry))
                    {
                        _window = null;
                        selectionLost = true;
                    }
                }
            }
            ApplyTaskbarPreference();
        }
        previous?.Dispose();
        if (fault is not null) CaptureFaulted?.Invoke(fault);
        if (selectionLost) Changed?.Invoke();
    }

    public void SetTaskbarHidden(bool hidden, bool reapply = false)
    {
        lock (_gate)
        {
            _hideTaskbar = hidden;
            ApplyTaskbarPreference(reapply);
        }
    }

    private void ApplyTaskbarPreference(bool reapply = false)
    {
        WindowEntry? target = null;
        if (_hideTaskbar) target = _window;
        ApplyTaskbarTarget(target, reapply);
    }

    private void ApplyTaskbarTarget(WindowEntry? target, bool reapply = false)
    {
        try
        {
            _taskbarVisibility.Apply(target, reapply);
            TaskbarVisibilityChanged?.Invoke(null);
        }
        catch (Exception ex) { TaskbarVisibilityChanged?.Invoke(ex.Message); }
    }

    private WindowCapture CreateCapture(WindowEntry entry)
    {
        // Windows Graphics Capture may reject a window removed from the taskbar.
        // Restore it before creating the capture item, then reapply the preference.
        var wasHidden = _taskbarVisibility.IsHidden(entry);
        ApplyTaskbarTarget(null);
        if (wasHidden) Thread.Sleep(100);
        var capture = new WindowCapture(entry.Handle);
        capture.FrameReady += (bytes, width, height) => OnFrame(capture, bytes, width, height);
        capture.RawFrameReady += (bytes, width, height) => OnRawFrame(capture, bytes, width, height);
        capture.Closed += () => OnClosed(capture);
        capture.Faulted += message => CaptureFaulted?.Invoke(message);
        capture.JpegEnabled = !_videoActive;
        try { capture.Start(); return capture; }
        catch { capture.Dispose(); throw; }
    }

    private void OnFrame(WindowCapture source, byte[] bytes, int width, int height)
    {
        lock (_gate)
        {
            if (_capture != source) return;
            _frame = new CapturedFrame(bytes, width, height, ++_sequence);
        }
    }

    private void OnRawFrame(WindowCapture source, byte[] bytes, int width, int height)
    {
        lock (_gate)
        {
            if (_capture != source) return;
        }
        RawFrameReady?.Invoke(bytes, width, height);
    }

    public void SetVideoActive(bool active)
    {
        lock (_gate)
        {
            _videoActive = active;
            if (_capture is not null) _capture.JpegEnabled = !active;
        }
    }

    private void OnClosed(WindowCapture source)
    {
        lock (_gate)
        {
            if (_capture != source) return;
            _capture = null;
            _window = null;
            _frame = null;
            ApplyTaskbarPreference();
        }
        source.Dispose();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        WindowCapture? capture;
        lock (_gate)
        {
            capture = _capture;
            _capture = null;
            _window = null;
            _frame = null;
            ApplyTaskbarPreference();
        }
        capture?.Dispose();
    }
}
