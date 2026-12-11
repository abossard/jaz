using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Jaz;

internal static class Clipboard
{
    public static async ValueTask<bool> CopyAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        (string FileName, string Arguments)[] commands = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? [("pbcopy", string.Empty)]
            : [("wl-copy", string.Empty), ("xclip", "-selection clipboard")];

        foreach ((string fileName, string arguments) in commands)
        {
            ProcessStartInfo start = new()
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            try
            {
                using Process process = new() { StartInfo = start };
                process.Start();
                await process.StandardInput.WriteAsync(text.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
                process.StandardInput.Close();
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (process.ExitCode == 0)
                {
                    return true;
                }
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or
                    System.ComponentModel.Win32Exception)
            {
            }
        }

        return false;
    }

    public static string CreateOsc52(string text) =>
        $"\u001b]52;c;{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))}\a";
}
