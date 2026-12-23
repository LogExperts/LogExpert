using ColumnizerLib;

using LogExpert.Core.Interfaces;

namespace LogExpert.UI.Controls.LogWindow;

// For column splitters: filter threads and saved filters keep them, but must not keep a closed window.
internal sealed class WeakLineSource (ILogLineSource source) : ILogLineSource
{
    private readonly WeakReference<ILogLineSource> _source = new(source);

    public int LineCount => _source.TryGetTarget(out var target) ? target.LineCount : 0;

    public ILogLineMemory GetLineMemory (int lineNum)
    {
        return _source.TryGetTarget(out var target) ? target.GetLineMemory(lineNum) : null!;
    }

    public string GetCurrentFileName (int lineNum)
    {
        return _source.TryGetTarget(out var target) ? target.GetCurrentFileName(lineNum) : string.Empty;
    }
}