using System.Diagnostics;
using FSH.CLI.Resources;
using Spectre.Console;

namespace FSH.CLI.Infrastructure;

/// <summary>
/// Shared process execution with cancellation, timeout, and output streaming.
/// </summary>
internal static class ProcessRunner
{
    /// <summary>
    /// Runs a process and returns its exit code. Output is streamed to the console in real-time.
    /// </summary>
    internal static async Task<int> RunAsync(
        string fileName,
        string arguments,
        IAnsiConsole console,
        string? workingDirectory = null,
        bool showOutput = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(console);

        var psi = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory()
        };

        using var process = Process.Start(psi);
        if (process is null) return 1;

        using var registration = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch { /* process may have already exited */ }
        });

        Task outputTask = showOutput
            ? StreamOutputAsync(process.StandardOutput, FshConstants.DimColor, console)
            : process.StandardOutput.ReadToEndAsync(cancellationToken);

        Task errorTask = showOutput
            ? StreamOutputAsync(process.StandardError, FshConstants.ErrorColor, console)
            : process.StandardError.ReadToEndAsync(cancellationToken);

        await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return process.ExitCode;
    }

    /// <summary>
    /// Runs a process and captures its stdout. Returns (exitCode == 0, stdout).
    /// </summary>
    internal static async Task<(bool success, string output)> CaptureAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null) return (false, string.Empty);

            using var registration = cancellationToken.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); }
                catch { /* process may have already exited */ }
            });

            // Drain stderr too, even though it's discarded: a full stderr pipe blocks the child.
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            string output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return (process.ExitCode == 0, output.Trim());
        }
        catch (OperationCanceledException)
        {
            return (false, string.Empty);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return (false, string.Empty);
        }
    }

    /// <summary>
    /// Runs a process without echoing it and returns its exit code with stdout and stderr
    /// combined, so a caller can show the output only when the step fails.
    /// </summary>
    internal static async Task<(int exitCode, string output)> RunQuietAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process is null) return (1, CliText.Format(CliStrings.Process_CouldNotStart, fileName));

        using var registration = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch { /* process may have already exited */ }
        });

        // Read both streams concurrently: a full stderr pipe blocks the child otherwise.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        string[] streams = await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        string output = string.Join(Environment.NewLine,
            streams.Select(s => s.Trim()).Where(s => s.Length > 0));
        return (process.ExitCode, output);
    }

    private static async Task StreamOutputAsync(StreamReader reader, string color, IAnsiConsole console)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                console.MarkupLine($"  [{color}]{line.EscapeMarkup()}[/]");
            }
        }
    }
}
