namespace LogExpert.Core.Classes.Log;

internal static class ScanThreads
{
    // Per scan. Half of the logical processors leave room for the UI and other scans; more than 12 threads gain nothing,
    // because memory bandwidth limits the reading.
    public static readonly int Count = Math.Clamp(Environment.ProcessorCount / 2, 1, 12);
}