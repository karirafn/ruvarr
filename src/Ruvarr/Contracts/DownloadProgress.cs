namespace Ruvarr.Contracts;

/// <summary>How far the running download is, as the Library status words show it (ADR 0017).</summary>
public closed record DownloadProgress
{
    public abstract string Words { get; }

    /// <summary>How much of a progress bar or ring is filled.</summary>
    public abstract int FilledPercent { get; }
}

/// <summary>Bytes are still arriving.</summary>
public sealed record PercentDownloaded : DownloadProgress
{
    public PercentDownloaded(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
        Value = value;
    }

    public int Value { get; }

    public override string Words => $"Downloading {Value}%";

    public override int FilledPercent => Value;
}

/// <summary>The file has arrived; subtitles, trimming and the handover to Sonarr or Radarr still run.</summary>
public sealed record FinishingUp : DownloadProgress
{
    public override string Words => "Finishing up";

    public override int FilledPercent => 100;
}
