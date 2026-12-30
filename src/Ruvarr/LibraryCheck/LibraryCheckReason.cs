namespace Ruvarr.LibraryCheck;

/// <summary>Why the check proposes to replace a file. When several hold, the last one listed here wins.</summary>
internal enum LibraryCheckReason
{
    /// <summary>Extra seconds from the program before or after.</summary>
    Leftovers,

    /// <summary>Picture lost to the old trimming.</summary>
    MissingPicture,

    /// <summary>English subtitles burned into the picture, while RÚV has a plain version.</summary>
    EnglishSubtitles,
}
