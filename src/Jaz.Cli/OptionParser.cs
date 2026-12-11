using System.Globalization;

namespace Jaz;

internal sealed class CliUsageException(string message) : Exception(message);

internal static class OptionParser
{
    public const string Usage =
        """
        Usage: jaz [options] [script-file]
               jaz -c <input>

        Options:
          --backend copilot|foundry|mock|vscode-lm
          --model <id>              --endpoint <uri>
          --api-key <value>          --max-cost <decimal>
          --max-iterations <int>     --plain
          --no-save                  --serve-stdio
          -h, --help
        """;

    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        CliOptions current = new();
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            switch (argument)
            {
                case "-h":
                case "--help":
                    current = current with { Help = true };
                    break;
                case "-c":
                    current = current with { Command = ReadValue(args, ref index, argument) };
                    break;
                case "--backend":
                    string backend = ReadValue(args, ref index, argument).ToLowerInvariant();
                    if (backend is not ("copilot" or "foundry" or "mock" or "vscode-lm"))
                    {
                        throw new CliUsageException("Backend must be copilot, foundry, or mock.");
                    }

                    current = current with
                    {
                        Backend = backend,
                        BackendSpecified = true
                    };
                    break;
                case "--model":
                    current = current with
                    {
                        Model = RequireNonWhiteSpace(ReadValue(args, ref index, argument), argument),
                        ModelSpecified = true
                    };
                    break;
                case "--endpoint":
                    current = current with
                    {
                        Endpoint = ParseEndpoint(ReadValue(args, ref index, argument), argument)
                    };
                    break;
                case "--api-key":
                    current = current with
                    {
                        ApiKey = RequireNonWhiteSpace(
                            ReadValue(args, ref index, argument),
                            argument)
                    };
                    break;
                case "--max-cost":
                    string costText = ReadValue(args, ref index, argument);
                    if (!decimal.TryParse(
                            costText,
                            NumberStyles.Number,
                            CultureInfo.InvariantCulture,
                            out decimal cost) ||
                        cost < 0)
                    {
                        throw new CliUsageException("--max-cost requires a nonnegative decimal.");
                    }

                    current = current with { MaxCost = cost };
                    break;
                case "--max-iterations":
                    string iterationText = ReadValue(args, ref index, argument);
                    if (!int.TryParse(
                            iterationText,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int iterations) ||
                        iterations <= 0)
                    {
                        throw new CliUsageException("--max-iterations requires a positive integer.");
                    }

                    current = current with { MaxIterations = iterations };
                    break;
                case "--plain":
                    current = current with { Plain = true };
                    break;
                case "--no-save":
                    current = current with { NoSave = true };
                    break;
                case "--serve-stdio":
                    current = current with { ServeStdio = true };
                    break;
                default:
                    if (argument.StartsWith("-", StringComparison.Ordinal))
                    {
                        throw new CliUsageException($"Unknown option '{argument}'.");
                    }

                    if (current.ScriptFile is not null)
                    {
                        throw new CliUsageException("Only one script file can be specified.");
                    }

                    if (current.Command is not null)
                    {
                        throw new CliUsageException("-c cannot be combined with a script file.");
                    }

                    current = current with { ScriptFile = argument };
                    break;
            }
        }

        Validate(current);
        return current;
    }

    public static bool TryParse(
        string[] args,
        out CliOptions? options,
        out string? error)
    {
        try
        {
            options = Parse(args);
            error = null;
            return true;
        }
        catch (CliUsageException exception)
        {
            options = null;
            error = exception.Message;
            return false;
        }
    }

    internal static Uri ParseEndpoint(string value, string option)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? endpoint) ||
            endpoint is null ||
            (endpoint.Scheme != Uri.UriSchemeHttps &&
             !(endpoint.Scheme == Uri.UriSchemeHttp &&
               (endpoint.IsLoopback))))
        {
            throw new CliUsageException($"{option} requires an absolute HTTPS URI.");
        }

        return endpoint;
    }

    private static void Validate(CliOptions options)
    {
        if (options.ServeStdio &&
            (options.Command is not null || options.ScriptFile is not null))
        {
            throw new CliUsageException("--serve-stdio cannot be combined with -c or a script file.");
        }

        if (!options.ServeStdio &&
            options.Backend.Equals("vscode-lm", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliUsageException("The vscode-lm backend requires --serve-stdio.");
        }

        if (options.Command is not null && options.ScriptFile is not null)
        {
            throw new CliUsageException("-c cannot be combined with a script file.");
        }

        if (options.BackendSpecified &&
            !options.Backend.Equals("foundry", StringComparison.OrdinalIgnoreCase))
        {
            if (options.ApiKey is not null)
            {
                throw new CliUsageException(
                    "--api-key is valid only for the foundry backend.");
            }

            if (options.Endpoint is not null)
            {
                throw new CliUsageException(
                    "--endpoint is valid only for the foundry backend.");
            }
        }
    }

    private static string ReadValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
        {
            throw new CliUsageException($"{option} requires a value.");
        }

        return args[++index];
    }

    private static string RequireNonWhiteSpace(string value, string option)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new CliUsageException($"{option} requires a nonempty value.");
        }

        return value;
    }
}
