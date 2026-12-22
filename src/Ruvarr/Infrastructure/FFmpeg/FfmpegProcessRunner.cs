using System.Diagnostics;

namespace Ruvarr.Infrastructure.FFmpeg;

internal static class FfmpegProcessRunner
{
    private const int StderrTailLineCount = 20;

    /// <exception cref="OperationCanceledException">The token was cancelled; the process has been killed.</exception>
    /// <exception cref="FfmpegProcessException">FFmpeg exited with a non-zero code.</exception>
    public static async Task RunAsync(
        string ffmpegPath,
        IEnumerable<string> arguments,
        Action<string>? onStderrLine,
        Action<string>? onStdoutLine,
        CancellationToken cancellationToken)
    {
        using Process process = new() { StartInfo = CreateStartInfo(ffmpegPath, arguments) };

        Queue<string> stderrTail = new(StderrTailLineCount);

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            onStderrLine?.Invoke(e.Data);

            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }

            if (stderrTail.Count == StderrTailLineCount)
            {
                stderrTail.Dequeue();
            }

            stderrTail.Enqueue(e.Data);
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                onStdoutLine?.Invoke(e.Data);
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await using (cancellationToken.Register(() =>
        {
            try { process.Kill(); }
#pragma warning disable CA1031 // Process may have already exited
            catch { /* Process may have already exited */ }
#pragma warning restore CA1031
        }))
        {
            await process.WaitForExitAsync(cancellationToken);
        }

        // A kill can end the process before WaitForExitAsync observes the token; its exit code must not mask the cancellation.
        cancellationToken.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
        {
            throw new FfmpegProcessException(process.ExitCode, stderrTail);
        }
    }

    private static ProcessStartInfo CreateStartInfo(string ffmpegPath, IEnumerable<string> arguments)
    {
        ProcessStartInfo psi = new()
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }
}
