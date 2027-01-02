// Compatibility helper used by the Text contract additions.
namespace dnSpy.Contracts.Text
{
    internal static class LegacyTextEscaping
    {
        public static string EscapeIdentifier(string? id, bool allowSpaces) =>
            dnSpy.Contracts.Decompiler.IdentifierEscaper.Escape(id, allowSpaces);
    }
}
