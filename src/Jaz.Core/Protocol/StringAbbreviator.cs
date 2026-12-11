namespace Jaz;

public static class StringAbbreviator
{
    public const int DefaultMaximumLength = 50_000;

    public static string Abbreviate(
        string value,
        int maximumLength = DefaultMaximumLength)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (maximumLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumLength));
        }

        if (value.Length <= maximumLength)
        {
            return value;
        }

        int head = maximumLength / 2;
        int tail = maximumLength - head;
        int omitted = value.Length - maximumLength;
        string marker = $"[...{omitted} characters omitted...]";
        if (tail == 0)
        {
            return value[..head] + marker;
        }

        return string.Concat(value.AsSpan(0, head), marker, value.AsSpan(value.Length - tail));
    }
}
