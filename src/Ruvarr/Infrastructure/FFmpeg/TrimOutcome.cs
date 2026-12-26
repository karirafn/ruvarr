namespace Ruvarr.Infrastructure.FFmpeg;

internal abstract record TrimOutcome
{
    private TrimOutcome()
    {
    }

    /// <summary>The file was replaced by one without the cut seconds.</summary>
    internal sealed record Trimmed(double StartCut, double EndCut) : TrimOutcome;

    /// <summary>The original file is unchanged.</summary>
    internal sealed record Untrimmed(string Reason) : TrimOutcome;
}
