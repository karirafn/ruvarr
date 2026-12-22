namespace Ruvarr.Infrastructure.FFmpeg;

// CA1032: the parameterless and message-only constructors would allow an exception without an exit code.
// S3871: it never crosses the assembly boundary; callers catch it as Exception.
#pragma warning disable CA1032, S3871
internal sealed class FfmpegProcessException : Exception
#pragma warning restore CA1032, S3871
{
    public FfmpegProcessException(int exitCode, IEnumerable<string> lastStderrLines)
        : base(FormatMessage(exitCode, lastStderrLines))
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }

    private static string FormatMessage(int exitCode, IEnumerable<string> lastStderrLines) =>
        $"FFmpeg exited with code {exitCode}:" + string.Concat(lastStderrLines.Select(line => Environment.NewLine + line));
}
