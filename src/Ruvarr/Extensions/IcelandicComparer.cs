using System.Globalization;

namespace Ruvarr.Extensions;

internal static class IcelandicComparer
{
#pragma warning disable CA1309 // Culture-sensitive comparison is intentional for Icelandic alphabetical ordering
    internal static readonly StringComparer Names = StringComparer.Create(new CultureInfo("is-IS"), CompareOptions.None);

    // Numeric ordering keeps "Þáttur 2 af 26" before "Þáttur 10 af 26".
    internal static readonly StringComparer Titles = StringComparer.Create(new CultureInfo("is-IS"), CompareOptions.NumericOrdering);
#pragma warning restore CA1309
}
