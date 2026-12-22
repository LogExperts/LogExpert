using ColumnizerLib;

namespace LogExpert.Core.Interfaces;

/// <summary>Evaluates one line and returns whether it produced a result.</summary>
/// <param name="lineNumber">The zero-based line number.</param>
/// <param name="line">The line, or null if it can't be read. Only valid during the call.</param>
/// <param name="result">The result for the line.</param>
public delegate bool LineEvaluator<T> (int lineNumber, ILogLineMemory? line, out T result);

/// <summary>Outcome of <see cref="IParallelLineScanner.ScanLines"/>.</summary>
/// <param name="Results">The results of all lines before <paramref name="EndLine"/>, in line order.</param>
/// <param name="EndLine">The end of the evaluated range: the requested one, or the line whose evaluation failed.</param>
/// <param name="Error">The exception that ended the scan early.</param>
public sealed record LineScanResult<T> (IReadOnlyList<T> Results, int EndLine, Exception? Error);

/// <summary>
/// Capability interface for evaluating many lines on several threads. Lines that are not in memory are read straight from
/// the file, so a scan of the whole file neither fills the buffer cache nor blocks its users.
/// </summary>
public interface IParallelLineScanner
{
    /// <summary>Evaluates the lines from <paramref name="startLine"/> up to, not including, <paramref name="endLine"/>.</summary>
    /// <param name="startLine">First line to evaluate.</param>
    /// <param name="endLine">Line after the last one to evaluate.</param>
    /// <param name="createEvaluator">Called by every scanning thread, once or a few times, so an evaluator may keep state that is not thread-safe.</param>
    /// <param name="reportProgress">Receives the number of evaluated lines from time to time, on one thread at a time.</param>
    /// <param name="cancellationToken">Cancels the scan with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The outcome, or null if the caller has to read line by line: the content allows nothing else (XML mode,
    /// preprocessing, remote files), the range is too small to be worth it or not completely loaded, or the file is gone.</returns>
    LineScanResult<T>? ScanLines<T> (int startLine, int endLine, Func<LineEvaluator<T>> createEvaluator, Action<int>? reportProgress, CancellationToken cancellationToken);
}