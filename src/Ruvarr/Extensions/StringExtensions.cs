using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Ruvarr.RomanNumerals;

namespace Ruvarr.Extensions;

internal static partial class StringExtensions
{
    internal static string? WithoutNumeralEnding(this string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return input;
        }

        string[] parts = input.Split(' ');

        if (parts.Length < 2)
        {
            return input;
        }

        if (!RomanNumeral.TryParse(parts[^1], out _) && !int.TryParse(parts[^1], out _))
        {
            return input;
        }

        string output = string.Join(' ', parts[..^1]).Trim();

        return output;
    }

    internal static string ToNfc(this string input) =>
        input.IsNormalized(NormalizationForm.FormC) ? input : input.Normalize(NormalizationForm.FormC);

    // A foreign name that only repeats the RÚV name, ignoring case, adds nothing beside it.
    internal static string? VisibleForeignName(this string? foreignName, string ruvName) =>
        string.IsNullOrWhiteSpace(foreignName)
        || string.Equals(foreignName.ToNfc(), ruvName.ToNfc(), StringComparison.OrdinalIgnoreCase)
            ? null
            : foreignName;

    internal static bool EqualsSanitized(this string a, string b) => a.Sanitized()
        .Equals(b.Sanitized(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Like <see cref="EqualsSanitized"/>, and also ignoring accents (combining marks) and one leading "The", "A" or "An".
    /// </summary>
    internal static bool EqualsFolded(this string a, string b) => a.Folded().Equals(b.Folded(), StringComparison.OrdinalIgnoreCase);

    internal static string WithoutLeadingArticle(this string input) => LeadingArticleRegex().Replace(input.Trim(), string.Empty);

    private static string Folded(this string input)
    {
        StringBuilder builder = new();
        foreach (char c in input.Sanitized().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).WithoutLeadingArticle();
    }

    internal static string Sanitized(this string input) => input
        .Normalize(NormalizationForm.FormC)
        .Replace(".", string.Empty, StringComparison.OrdinalIgnoreCase)
        .RemoveSoftHyphens()
        .RemoveNonUnicodeCharacters()
        .RemoveExtraWhitespaces()
        .Trim();

    private static string RemoveNonUnicodeCharacters(this string input) => NonUnicodeCharactersRegex().Replace(input, " ");

    private static string RemoveExtraWhitespaces(this string input) => ExtraWhiteSpacesRegex().Replace(input, " ");

    // https://en.wikipedia.org/wiki/Soft_hyphen
    private static string RemoveSoftHyphens(this string input) => input.Replace("\u00AD", string.Empty, StringComparison.OrdinalIgnoreCase);

    internal static bool HasYearSuffix(this string? input) =>
        !string.IsNullOrWhiteSpace(input) && YearSuffixRegex().IsMatch(input);

    internal static string? WithoutYearSuffix(this string? input)
    {
        if (!input.HasYearSuffix())
        {
            return input;
        }

        return YearSuffixRegex().Replace(input!, string.Empty).Trim();
    }

    [GeneratedRegex(@"^(?:the|a|an)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingArticleRegex();

    [GeneratedRegex(@"\(\d{4}\)\s*$")]
    private static partial Regex YearSuffixRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]")]
    private static partial Regex NonUnicodeCharactersRegex();

    [GeneratedRegex(@" +")]
    private static partial Regex ExtraWhiteSpacesRegex();
}