namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

/// <summary>
/// A stub ffmpeg and ffprobe that record every call. ffprobe answers from files the test writes; ffmpeg writes
/// "trimmed" to its output file, prints the decode errors to stderr for a null output, and exits 1 for any call
/// whose arguments contain the fail-on text. A measuring call with a picture output writes frame-count.txt
/// (default 80) numbered JPEG files, each holding its own number.
/// </summary>
internal static class TrimStub
{
    public const string Script = """
        dir="$(dirname "$0")"
        { printf '%s\n' "$STUB_NAME"; for arg; do printf '%s\n' "$arg"; done; printf -- '--\n'; } >> "$dir/calls"
        for last; do :; done
        if [ "$STUB_NAME" = ffprobe ]; then
          case "$*" in
            *packet=*) cat "$dir/packets.txt" ;;
            *.trim-out.mp4*) cat "$dir/out-probe.json" ;;
            *) cat "$dir/source-probe.json" ;;
          esac
          exit 0
        fi
        if [ -f "$dir/fail-on.txt" ] && printf '%s' "$*" | grep -q -F -- "$(cat "$dir/fail-on.txt")"; then exit 1; fi
        if [ -f "$dir/wait-on.txt" ] && printf '%s' "$*" | grep -q -F -- "$(cat "$dir/wait-on.txt")"; then
          printf 'partial' > "$last"
          echo $$ > "$dir/pid"
          exec sleep 30
        fi
        case "$last" in *%03d.jpg)
          count=80; [ -f "$dir/frame-count.txt" ] && count="$(cat "$dir/frame-count.txt")"
          i=0; while [ "$i" -lt "$count" ]; do printf '%d' "$i" > "$(printf "$last" "$i")"; i=$((i+1)); done
          last=-
        ;; esac
        if [ "$last" = "-" ]; then
          [ -f "$dir/decode-errors.txt" ] && cat "$dir/decode-errors.txt" >&2
          [ -f "$dir/measure-stdout.txt" ] && case "$*" in
            *signalstats*) cat "$dir/motion-stdout.txt" ;;
            *-sseof*) cat "$dir/end-stdout.txt"; cat "$dir/end-stderr.txt" >&2 ;;
            *) cat "$dir/measure-stdout.txt"; cat "$dir/start-stderr.txt" >&2 ;;
          esac
          exit 0
        fi
        printf 'trimmed' > "$last"
        exit 0
        """;

    public static string Probe(
        string videoCodec = "h264",
        string videoStart = "0.000000",
        bool audio = true,
        string audioStart = "0.000000",
        bool subtitles = true,
        string duration = "30.000000")
    {
        List<string> streams = [$$"""{"codec_name":"{{videoCodec}}","codec_type":"video","start_time":"{{videoStart}}"}"""];
        if (audio)
        {
            streams.Add($$"""{"codec_name":"aac","codec_type":"audio","start_time":"{{audioStart}}"}""");
        }

        if (subtitles)
        {
            streams.Add("""{"codec_name":"mov_text","codec_type":"subtitle","start_time":"0.000000"}""");
        }

        return $$$"""{"streams":[{{{string.Join(",", streams)}}}],"format":{"duration":"{{{duration}}}"}}""";
    }

    public static async Task<IReadOnlyList<Call>> ReadCallsAsync(StubFfmpeg stub)
    {
        string path = Path.Combine(stub.Directory, "calls");
        if (!File.Exists(path))
        {
            return [];
        }

        List<Call> calls = [];
        List<string> current = [];
        foreach (string line in await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken))
        {
            if (line == "--")
            {
                calls.Add(new Call(current[0], [.. current.Skip(1)]));
                current = [];
            }
            else
            {
                current.Add(line);
            }
        }

        return calls;
    }

    internal sealed record Call(string Program, IReadOnlyList<string> Arguments)
    {
        public bool IsFfmpeg => Program == "ffmpeg";

        public string Output => Arguments[^1];
    }
}
