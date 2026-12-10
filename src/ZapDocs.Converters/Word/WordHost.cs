using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>
/// Owns ONE Word.Application on ONE dedicated STA thread. Every COM call happens on that thread;
/// callers get Tasks back and are never blocked. Word is started lazily and quit when the last lease ends.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WordHost
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The process-wide host shared by all Word converters.</summary>
    public static WordHost Instance { get; } = new();

    private readonly BlockingCollection<Action> _queue = new();
    private readonly object _gate = new();
    private Thread? _thread;
    private int _leases;

    // Touched only by the STA thread (except _pid/_dead which the watchdog thread reads/writes).
    private object? _app;
    private volatile int _pid;
    private volatile bool _dead;
    private volatile string? _version;

    private WordHost()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => KillWord();
    }

    /// <summary>Takes a lease (keeps Word alive) and starts Word. Pair with <see cref="EndBatchAsync"/>.</summary>
    public async Task BeginBatchAsync(CancellationToken ct)
    {
        lock (_gate) { _leases++; }
        try
        {
            await RunCore(_ => { }, StartTimeout, ct).ConfigureAwait(false);
        }
        catch
        {
            await ReleaseLeaseAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Releases one lease; Word is quit when none remain.</summary>
    public async Task EndBatchAsync()
    {
        try { await ReleaseLeaseAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log.Warn($"Word EndBatch: {ex.Message}"); }
    }

    /// <summary>
    /// Runs <paramref name="op"/> on the Word thread with the Word Application object. Starts Word if needed
    /// and quits it afterwards when no batch holds it. If the operation exceeds <paramref name="timeout"/>,
    /// only our Word process is killed and a <see cref="ConversionException"/> is thrown.
    /// </summary>
    public async Task RunAsync(Action<object> op, TimeSpan timeout, CancellationToken ct)
    {
        lock (_gate) { _leases++; }
        try
        {
            await RunCore(op, timeout, ct).ConfigureAwait(false);
        }
        finally
        {
            try { await ReleaseLeaseAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Warn($"Word release: {ex.Message}"); }
        }
    }

    private Task ReleaseLeaseAsync()
    {
        bool idle;
        lock (_gate)
        {
            _leases = Math.Max(0, _leases - 1);
            idle = _leases == 0;
        }
        if (!idle)
            return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try { QuitIfIdle(); }
            catch (Exception ex) { Log.Warn($"Word quit failed: {ex.Message}"); }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    private Task RunCore(Action<object> op, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() => Execute(op, timeout, ct, tcs));
        return tcs.Task;
    }

    private void Enqueue(Action work)
    {
        lock (_gate)
        {
            if (_thread is null)
            {
                _thread = new Thread(ThreadMain) { IsBackground = true, Name = "ZapDocs.WordHost" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }
        _queue.Add(work);
    }

    private void ThreadMain()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try { work(); }
            catch (Exception ex) { Log.Error("Unhandled error on Word thread", ex); }
        }
    }

    // ---- everything below runs on the STA thread ----

    private void Execute(Action<object> op, TimeSpan timeout, CancellationToken ct, TaskCompletionSource tcs)
    {
        try
        {
            ct.ThrowIfCancellationRequested();

            for (var attempt = 0; ; attempt++)
            {
                var app = EnsureApp();
                var wd = new Watchdog(KillWord, timeout);
                try
                {
                    op(app);
                    tcs.TrySetResult();
                    return;
                }
                catch (Exception ex) when (wd.Fired)
                {
                    _dead = true;
                    Log.Error("Word operation timed out; Word process was killed", ex);
                    throw new ConversionException(ConversionErrorCode.EngineFailed,
                        $"Microsoft Word did not respond within {(int)timeout.TotalSeconds} seconds and was closed.", ex);
                }
                catch (COMException ex) when (attempt == 0 && IsDisconnected(ex))
                {
                    Log.Warn($"Word disconnected (0x{unchecked((uint)ex.HResult):X8}); restarting Word once.");
                    DropApp();
                }
                finally
                {
                    wd.Dispose();
                    if (wd.Fired)
                        _dead = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            tcs.TrySetCanceled();
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    private object EnsureApp()
    {
        if (_dead)
            DropApp();
        if (_app is not null)
            return _app;

        var type = WordDetector.WordType
            ?? throw new ConversionException(ConversionErrorCode.EngineFailed, "Microsoft Word is not installed.");

        // Word is started invisibly, so a first-run dialog (licence, sign-in, "start in safe mode?") would block
        // CreateInstance forever. A start-up watchdog kills any WINWORD process that appeared since we began.
        var before = WordProcessIds();
        object? created = null;
        var startWd = new Watchdog(() => KillNewWordProcesses(before), StartTimeout);
        try
        {
            created = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("Word.Application could not be created.");
            dynamic app = created;

            // Never take over a Word instance that already has the user's documents open.
            int openCount = 0;
            dynamic docs = app.Documents;
            try { openCount = (int)docs.Count; }
            finally { Release((object)docs); }
            if (openCount > 0)
                throw new ConversionException(ConversionErrorCode.EngineFailed,
                    "Microsoft Word is in use with open documents; ZapDocs will not use it.");

            Try("Visible", () => app.Visible = false);
            Try("DisplayAlerts", () => app.DisplayAlerts = 0);          // wdAlertsNone
            Try("ScreenUpdating", () => app.ScreenUpdating = false);
            Try("AutomationSecurity", () => app.AutomationSecurity = 3); // msoAutomationSecurityForceDisable

            // Process id: the WINWORD process that appeared during CreateInstance (reliable even for an
            // invisible Word, whose Hwnd is often 0). Fall back to the window handle.
            var started = WordProcessIds();
            started.ExceptWith(before);
            int pid = started.Count == 1 ? started.First() : 0;
            if (pid == 0)
            {
                try
                {
                    int hwnd = (int)app.Hwnd;
                    if (hwnd != 0)
                    {
                        GetWindowThreadProcessId(new IntPtr(hwnd), out uint p);
                        pid = (int)p;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not get Word window handle: {ex.Message}");
                }
            }
            if (pid == 0)
                Log.Warn($"Word process id unknown ({started.Count} new WINWORD processes); watchdog cannot kill a hung Word.");

            try { _version = (string)app.Version; } catch { _version = null; }

            if (startWd.Fired)
                throw new TimeoutException("Word start-up watchdog fired.");

            _pid = pid;
            _dead = false;
            _app = created;
            Log.Info($"Word {_version} started (pid {pid}).");
            return created;
        }
        catch (ConversionException)
        {
            Release(created);
            throw;
        }
        catch (Exception ex) when (startWd.Fired)
        {
            Release(created);
            Log.Error("Word did not start in time; the new Word process was killed.", ex);
            throw new ConversionException(ConversionErrorCode.EngineFailed,
                $"Microsoft Word did not start within {(int)StartTimeout.TotalSeconds} seconds. It may be waiting for a " +
                "dialog (activation, sign-in or safe mode). Open Word once normally and close it, then try again.", ex);
        }
        catch (Exception ex)
        {
            Release(created);
            throw new ConversionException(ConversionErrorCode.EngineFailed,
                "Could not start Microsoft Word: " + ex.Message, ex);
        }
        finally
        {
            startWd.Dispose();
        }
    }

    /// <summary>Word version string such as "16.0", known once Word has started on the host thread.</summary>
    public string? Version => _version;

    private static HashSet<int> WordProcessIds()
    {
        var ids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("WINWORD"))
        {
            using (p) ids.Add(p.Id);
        }
        return ids;
    }

    private static void KillNewWordProcesses(HashSet<int> before)
    {
        foreach (var p in Process.GetProcessesByName("WINWORD"))
        {
            using (p)
            {
                if (before.Contains(p.Id))
                    continue;
                try
                {
                    Log.Warn($"Killing Word process {p.Id} that did not finish starting.");
                    p.Kill();
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not kill Word process {p.Id}: {ex.Message}");
                }
            }
        }
    }

    private void QuitIfIdle()
    {
        lock (_gate)
        {
            if (_leases > 0)
                return;
        }
        if (_app is null)
            return;
        if (_dead)
        {
            DropApp();
            return;
        }

        var wd = new Watchdog(KillWord, QuitTimeout);
        try
        {
            dynamic app = _app!;
            int count = 0;
            dynamic docs = app.Documents;
            try { count = (int)docs.Count; }
            finally { Release((object)docs); }

            if (count == 0)
            {
                app.Quit(0); // wdDoNotSaveChanges
                Log.Info("Word quit.");
            }
            else
            {
                Log.Warn($"Word still has {count} open document(s); not quitting.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Word quit error: {ex.Message}");
        }
        finally
        {
            wd.Dispose();
        }

        DropApp();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private void DropApp()
    {
        Release(_app);
        _app = null;
        _pid = 0;
        _dead = false;
    }

    /// <summary>Kills only the Word process this host started (verified by name).</summary>
    private void KillWord()
    {
        var pid = _pid;
        if (pid == 0)
            return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.ProcessName.Equals("WINWORD", StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn($"Killing Word process {pid}.");
                p.Kill();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not kill Word process {pid}: {ex.Message}");
        }
    }

    internal static bool IsDisconnected(COMException ex)
    {
        var hr = unchecked((uint)ex.HResult);
        return hr is 0x800706BA or 0x80010108 or 0x800706BE or 0x80010007;
    }

    internal static void Release(object? o)
    {
        try
        {
            if (o is not null && Marshal.IsComObject(o))
                Marshal.FinalReleaseComObject(o);
        }
        catch
        {
            // ignore
        }
    }

    private static void Try(string name, Action set)
    {
        try { set(); }
        catch (Exception ex) { Log.Warn($"Word setting {name} failed: {ex.Message}"); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
