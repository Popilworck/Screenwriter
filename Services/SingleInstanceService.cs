using System.Threading;

namespace Screenwriter.Services;

/// <summary>
/// Enforces a single per-user instance of Screenwriter and signals the running
/// instance to show its drawing overlay when launched a second time.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = "Local\\Screenwriter_SingleInstance_Mutex_v1";
    private const string ActivateEventName = "Local\\Screenwriter_ActivateOverlay_Event_v1";

    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _waitHandle;
    private bool _ownsMutex;
    private bool _disposed;

    public event Action? ActivateRequested;

    /// <summary>
    /// Returns true if this is the primary instance.
    /// Returns false if another instance is already running (after signaling it to open).
    /// </summary>
    public bool TryAcquirePrimaryInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            SignalExistingInstance();
            return false;
        }

        _ownsMutex = true;
        _activateEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            ActivateEventName);

        _waitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, timedOut) =>
            {
                if (!timedOut && !_disposed)
                {
                    ActivateRequested?.Invoke();
                }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);

        return true;
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
            existingEvent.Set();
        }
        catch
        {
            // Existing instance may still be starting up or exiting; ignore safely
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _waitHandle?.Unregister(null);
        _waitHandle = null;

        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_mutex != null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
