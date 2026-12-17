using Lumina.Text.ReadOnly;

namespace AuraHud;

internal static class StatusText
{
    // Keep direct text and visible line breaks, drop formatting macros and stray control characters.
    public static string Plain(ReadOnlySeString value)
    {
        var text = value.ExtractText(false, "").ReplaceLineEndings("\n");
        return new string(text.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray());
    }
}
