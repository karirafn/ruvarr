using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.LibraryCheck;

namespace Ruvarr.UnitTests.LibraryCheck;

/// <summary>
/// Stands in for FFmpeg's picture output: 80 frames per window in the folder the check hands it, each file
/// holding its window and number, as "start 14".
/// </summary>
internal static class FakeEdgeFrames
{
    public const int FramesPerWindow = 80;

    public static EdgeFrames Write(string folder, EdgeMeasurements measurements) =>
        new(measurements, WriteWindow(folder, "start"), WriteWindow(folder, "end"));

    public static string NewDirectory() => Path.Combine(Path.GetTempPath(), $"ruvarr-frames-{Guid.NewGuid():N}");

    public static LibraryCheckFrames Store(string directory) => new(directory, NullLogger<LibraryCheckFrames>.Instance);

    public static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static WindowFrames WriteWindow(string folder, string window)
    {
        string windowFolder = Directory.CreateDirectory(Path.Combine(folder, window)).FullName;
        List<string> paths = [];
        for (int i = 0; i < FramesPerWindow; i++)
        {
            string path = Path.Combine(windowFolder, $"{i:000}.jpg");
            File.WriteAllText(path, $"{window} {i}");
            paths.Add(path);
        }

        return new WindowFrames(paths);
    }
}
