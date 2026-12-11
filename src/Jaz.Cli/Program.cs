namespace Jaz;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            CliOptions options = OptionParser.Parse(args);
            if (options.Help)
            {
                Console.Out.WriteLine(OptionParser.Usage);
                return 0;
            }

            options = options
                .ApplySettings(JazSettings.Load())
                .NormalizeEnvironment();
            if (options.ServeStdio)
            {
                using Stream rawIn = Console.OpenStandardInput();
                using Stream rawOut = Console.OpenStandardOutput();
                Console.SetOut(Console.Error);
                return await StdioHostServer
                    .RunAsync(options, rawIn, rawOut, Console.Error)
                    .ConfigureAwait(false);
            }

            ConsoleApp app = new(
                options,
                Console.In,
                Console.Out,
                error: Console.Error);
            return await app.RunAsync().ConfigureAwait(false);
        }
        catch (CliUsageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(OptionParser.Usage);
            return 2;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"jaz: {exception.Message}");
            return 1;
        }
    }
}
