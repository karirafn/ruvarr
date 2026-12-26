using System.ComponentModel;
using System.Diagnostics;


using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

/// <summary>
/// A POSIX shell script standing in for the ffmpeg and ffprobe executables, plus a scratch directory for the
/// files a test hands to <see cref="FfmpegService"/>.
/// </summary>
internal sealed class StubFfmpeg : IDisposable
{
    private const int TextFileBusy = 26;

    // Linux refuses to exec a file while any process holds it open for writing (ETXTBSY). A process
    // that another test forks while this one writes its script inherits the write handle until it
    // execs, so a freshly written script can fail to start. Each test therefore gets only its
    // script body and a symlink to one launcher, written once and proven executable before use.
    private static readonly Lazy<string> Launcher = new(CreateLauncher);

    private readonly string _scriptPath;

    public StubFfmpeg(string scriptBody)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub ffmpeg is a POSIX shell script.");

        Directory = System.IO.Directory.CreateTempSubdirectory("ruvarr-ffmpeg-").FullName;
        File.WriteAllText(Path.Combine(Directory, "body.sh"), scriptBody + "\n");
        _scriptPath = Path.Combine(Directory, "ffmpeg");
        File.CreateSymbolicLink(_scriptPath, Launcher.Value);
        File.CreateSymbolicLink(Path.Combine(Directory, "ffprobe"), Launcher.Value);
    }

    public string Directory { get; }

    public FfmpegService CreateService(TimeProvider? timeProvider = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ruvarr:FfmpegPath"] = _scriptPath })
            .Build();

        return new FfmpegService(configuration, timeProvider ?? TimeProvider.System);
    }

    public static async Task<int> WaitForPidAsync(string pidPath)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(pidPath) && int.TryParse(await File.ReadAllTextAsync(pidPath), out int pid))
            {
                return pid;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The stub ffmpeg did not start.");
    }

    public static async Task<bool> HasExitedAsync(int pid)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (!await IsRunningAsync(pid))
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private static async Task<bool> IsRunningAsync(int pid)
    {
        try
        {
            string stat = await File.ReadAllTextAsync($"/proc/{pid}/stat");
            return !stat.Contains(") Z ", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            // The /proc entry vanishes once the process is reaped, which can happen mid-read and surfaces as ESRCH.
            return false;
        }
    }

    private static string CreateLauncher()
    {
        string directory = System.IO.Directory.CreateTempSubdirectory("ruvarr-ffmpeg-launcher-").FullName;
        string path = Path.Combine(directory, "ffmpeg");

        // $0 is the symlink, so the body runs from the test's own directory; exec keeps the PID.
        // STUB_NAME tells the body whether it was run as ffmpeg or ffprobe.
        File.WriteAllText(path, """
            #!/bin/sh
            body="$(dirname "$0")/body.sh"
            [ -f "$body" ] || exit 0
            STUB_NAME="$(basename "$0")" exec /bin/sh "$body" "$@"

            """);

        // CA1416 cannot tell that SkipWhen has already ended the test on Windows.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        WaitUntilExecutable(path);
        return path;
    }

    private static void WaitUntilExecutable(string path)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using Process process = Process.Start(path);
                process.WaitForExit();
                return;
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == TextFileBusy && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(20);
            }
        }
    }

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
}
