using System.Globalization;

namespace Ruvarr.Extensions;

internal static class IcelandicComparer
{
#pragma warning disable CA1309 // Culture-sensitive comparison is intentional for Icelandic alphabetical ordering
    internal static readonly StringComparer Names = StringComparer.Create(new CultureInfo("is-IS"), CompareOptions.None);
#pragma warning restore CA1309
}
