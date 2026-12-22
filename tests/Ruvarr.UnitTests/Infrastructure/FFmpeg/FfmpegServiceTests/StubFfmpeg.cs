using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

/// <summary>
/// A POSIX shell script standing in for the ffmpeg executable, plus a scratch directory for the
/// files a test hands to <see cref="FfmpegService"/>.
/// </summary>
internal sealed class StubFfmpeg : IDisposable
{
    private readonly string _scriptPath;

    public StubFfmpeg(string scriptBody)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub ffmpeg is a POSIX shell script.");

        Directory = System.IO.Directory.CreateTempSubdirectory("ruvarr-ffmpeg-").FullName;
        _scriptPath = Path.Combine(Directory, "ffmpeg");
        File.WriteAllText(_scriptPath, "#!/bin/sh\n" + scriptBody + "\n");

        // CA1416 cannot tell that SkipWhen has already ended the test on Windows.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public string Directory { get; }

    public FfmpegService CreateService(TimeProvider? timeProvider = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ruvarr:FfmpegPath"] = _scriptPath })
            .Build();

        return new FfmpegService(configuration, timeProvider ?? TimeProvider.System, NullLogger<FfmpegService>.Instance);
    }

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
}
