namespace LogExpert.UI.Tests;

// The test projects run at the same time but share one clipboard, and ClipboardHelperTests blocks it for seconds.
// LogExpert.Tests links this file.
internal sealed class ClipboardTurn : IDisposable
{
    private readonly Mutex _mutex = new(false, "LogExpertClipboardTests");
    private readonly bool _isOwned;

    public ClipboardTurn ()
    {
        try
        {
            _isOwned = _mutex.WaitOne(TimeSpan.FromSeconds(60));
        }
        catch (AbandonedMutexException)
        {
            _isOwned = true; // the other test process has crashed
        }
    }

    public void Dispose ()
    {
        if (_isOwned)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }
}