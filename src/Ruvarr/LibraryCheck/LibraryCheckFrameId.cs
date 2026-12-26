using System.Diagnostics.CodeAnalysis;

namespace Ruvarr.LibraryCheck;

/// <summary>The identifier of one stored picture of a proposed cut; also its file name.</summary>
internal readonly record struct LibraryCheckFrameId(Guid Value)
{
    public static LibraryCheckFrameId New() => new(Guid.NewGuid());

    /// <summary>Accepts only the 32 hexadecimal digits <see cref="ToString"/> writes.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out LibraryCheckFrameId id)
    {
        bool parsed = Guid.TryParseExact(text, "N", out Guid value);
        id = new LibraryCheckFrameId(value);
        return parsed;
    }

    public override string ToString() => Value.ToString("N");
}

/// <summary>The pictures on each side of one proposed cut; either is null when it couldn't be read.</summary>
internal sealed record CutFrames(LibraryCheckFrameId? Removed, LibraryCheckFrameId? Kept)
{
    public IEnumerable<LibraryCheckFrameId> Ids => new[] { Removed, Kept }.OfType<LibraryCheckFrameId>();
}
