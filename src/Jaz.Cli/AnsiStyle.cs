namespace Jaz;

internal sealed class AnsiStyle
{
    private const string Reset = "\u001b[0m";
    private readonly bool _enabled;

    public AnsiStyle(TextWriter output, bool plain, bool interactive)
    {
        ArgumentNullException.ThrowIfNull(output);
        _enabled = !plain &&
                   interactive &&
                   ReferenceEquals(output, Console.Out) &&
                   !Console.IsOutputRedirected &&
                   Environment.GetEnvironmentVariable("NO_COLOR") is null &&
                   !string.Equals(
                       Environment.GetEnvironmentVariable("TERM"),
                       "dumb",
                       StringComparison.OrdinalIgnoreCase);
    }

    public bool Enabled => _enabled;

    public string Prompt(string text) => Style(text, "36;1");

    public string Answer(string text) => Style(text, "32");

    public string Error(string text) => Style(text, "31;1");

    public string Code(string text) => Style(text, "34");

    public string Typed(string text) => Style(text, "35");

    public string Command(string text) => Style(text, "33");

    private string Style(string text, string code) =>
        _enabled ? $"\u001b[{code}m{text}{Reset}" : text;
}
