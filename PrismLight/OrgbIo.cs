namespace PrismLight;

/// <summary>Runs OpenRGB calls on their own thread with a time limit. OpenRGB.NET waits forever for a reply the
/// OpenRGB server sometimes never sends (seen with the keyboard's mode re-assert), and that used to freeze every zone.
/// Now a call that takes too long throws <see cref="TimeoutException"/>; the stuck thread is left behind and the
/// engine reconnects with a fresh client.</summary>
sealed class OrgbIo
{
    Thread? _thread;
    AutoResetEvent _go = new(false), _done = new(false);
    Action? _job;
    Exception? _error;

    /// <summary>Set when a call timed out; the engine then drops the connection and reconnects.</summary>
    public bool Broken { get; set; }
    public string BrokenIn { get; private set; } = "";
    static bool _testHung;

    public void Run(Action job, int timeoutMs = 3000, [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        // test hook: PRISMLIGHT_TEST_ORGB_HANG_SECONDS=N makes one OpenRGB call hang forever after N seconds
        if (!_testHung && int.TryParse(Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_ORGB_HANG_SECONDS"), out var hangAfter)
            && (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds > hangAfter)
        { _testHung = true; var real = job; job = () => { Thread.Sleep(Timeout.Infinite); real(); }; }
        if (_thread == null || !_thread.IsAlive) Start();
        _job = job; _error = null;
        _go.Set();
        if (!_done.WaitOne(timeoutMs))
        {
            Broken = true; BrokenIn = caller;
            _thread = null; // abandon it (it unblocks, or not, when the client is disposed)
            _go = new AutoResetEvent(false); _done = new AutoResetEvent(false);
            throw new TimeoutException($"OpenRGB didn't answer within {timeoutMs / 1000.0:0.#} s");
        }
        if (_error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_error);
    }

    public T Run<T>(Func<T> job, int timeoutMs = 3000, [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        T result = default!;
        Run(() => { result = job(); }, timeoutMs, caller); // statement lambda: picks the Action overload, not this one
        return result;
    }

    void Start()
    {
        var go = _go; var done = _done;
        _thread = new Thread(() =>
        {
            while (true)
            {
                go.WaitOne();
                if (!ReferenceEquals(go, _go)) return; // replaced after a timeout
                try { _job?.Invoke(); } catch (Exception ex) { _error = ex; }
                if (!ReferenceEquals(done, _done)) return; // it finished, but too late: nobody is waiting any more
                done.Set();
            }
        }) { IsBackground = true, Name = "PrismLight OpenRGB I/O" };
        _thread.Start();
    }
}
