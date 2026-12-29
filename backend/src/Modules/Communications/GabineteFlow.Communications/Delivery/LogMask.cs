namespace GabineteFlow.Communications;

/// <summary>Patient contacts never reach the logs in clear: enough to tell messages apart, not to contact anyone.</summary>
internal static class LogMask
{
    public static string Contact(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0)
        {
            return "—";
        }

        var at = text.IndexOf('@');
        if (at > 0)
        {
            return $"{text[0]}***@{text[(at + 1)..]}";
        }

        var digits = text.Where(char.IsDigit).ToArray();
        return digits.Length <= 2 ? "***" : $"***{new string(digits[^2..])}";
    }
}
