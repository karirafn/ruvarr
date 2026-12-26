namespace Ruvarr.LibraryCheck;

/// <summary>The current library check and the rows it found so far; one run at a time, kept in memory.</summary>
internal abstract record LibraryCheckState(string RunId, IReadOnlyList<LibraryCheckRow> Rows)
{
    public static LibraryCheckState NotRun { get; } = new Idle();

    public sealed record Idle() : LibraryCheckState(string.Empty, []);

    public sealed record Running(string RunId, int CheckedCount, int TotalCount, IReadOnlyList<LibraryCheckRow> Rows)
        : LibraryCheckState(RunId, Rows);

    public sealed record Stopped(string RunId, int CheckedCount, int TotalCount, IReadOnlyList<LibraryCheckRow> Rows)
        : LibraryCheckState(RunId, Rows);

    public sealed record Finished(string RunId, int TotalCount, IReadOnlyList<LibraryCheckRow> Rows)
        : LibraryCheckState(RunId, Rows);

    public sealed record Failed(string RunId, string Reason) : LibraryCheckState(RunId, []);
}

internal sealed record LibraryCheckChangedEvent(LibraryCheckState State);
