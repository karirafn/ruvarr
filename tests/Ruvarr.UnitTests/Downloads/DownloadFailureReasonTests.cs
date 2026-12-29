using System.ComponentModel;
using Ruvarr.Downloads;
using Ruvarr.Infrastructure.FFmpeg;
using Shouldly;

namespace Ruvarr.UnitTests.Downloads;

public sealed class DownloadFailureReasonTests
{
    private static FfmpegProcessException Process(int code, params string[] lines) => new(code, lines);

    [Fact]
    public void Disk_full_log_line_maps_to_disk_full() =>
        DownloadFailureReason.ForDownload(Process(228, "x", "Error closing file: No space left on device"))
            .ShouldBe("The downloads disk is full");

    [Fact]
    public void Disk_full_io_exception_maps_to_disk_full() =>
        DownloadFailureReason.ForDownload(new IOException("full") { HResult = 28 })
            .ShouldBe("The downloads disk is full");

    [Fact]
    public void Removed_episode_maps_to_no_longer_serves() =>
        DownloadFailureReason.ForDownload(Process(8, "Error opening input: Server returned 404 Not Found"))
            .ShouldBe("RÚV no longer serves this episode");

    [Fact]
    public void Forbidden_maps_to_refused_access() =>
        DownloadFailureReason.ForDownload(Process(8, "Error opening input: Server returned 403 Forbidden (access denied)"))
            .ShouldBe("RÚV refused access to this episode");

    [Fact]
    public void Missing_segment_404_without_open_error_is_generic() =>
        DownloadFailureReason.ForDownload(Process(8, "Server returned 404 Not Found"))
            .ShouldBe("FFmpeg download failed");

    [Fact]
    public void Disk_full_wins_over_404() =>
        DownloadFailureReason.ForDownload(Process(8, "Error opening input: Server returned 404 Not Found", "No space left on device"))
            .ShouldBe("The downloads disk is full");

    [Fact]
    public void Timeout_maps_to_stalled() =>
        DownloadFailureReason.ForDownload(new TimeoutException())
            .ShouldBe("The download stalled: no data for 5 minutes");

    [Fact]
    public void Segment_loss_maps_to_lost_parts() =>
        DownloadFailureReason.ForDownload(new FfmpegSegmentLossException(2))
            .ShouldBe("Parts of the RÚV stream could not be downloaded");

    [Fact]
    public void Win32_exception_maps_to_not_started() =>
        DownloadFailureReason.ForDownload(new Win32Exception("no ffmpeg"))
            .ShouldBe("FFmpeg could not be started");

    [Fact]
    public void Connection_refused_is_generic() =>
        DownloadFailureReason.ForDownload(Process(8, "Error opening input: Connection refused"))
            .ShouldBe("FFmpeg download failed");

    [Fact]
    public void Other_exception_is_generic() =>
        DownloadFailureReason.ForDownload(new InvalidOperationException())
            .ShouldBe("FFmpeg download failed");

    [Fact]
    public void Move_disk_full_maps_to_disk_full() =>
        DownloadFailureReason.ForMove(new IOException("full") { HResult = 28 })
            .ShouldBe("The downloads disk is full");

    [Fact]
    public void Other_move_failure_keeps_move_text() =>
        DownloadFailureReason.ForMove(new IOException("busy"))
            .ShouldBe("Failed to move file to completed directory");
}
