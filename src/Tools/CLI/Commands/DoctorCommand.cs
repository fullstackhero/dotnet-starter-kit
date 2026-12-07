using System.Net.NetworkInformation;
using AnyCli.Commands.Execution;
using AnyCli.SpectreConsole;
using FSH.CLI.Infrastructure;
using FSH.CLI.Resources;
using Spectre.Console;

namespace FSH.CLI.Commands;

public sealed class DoctorCommand : NoParametersAsyncCommand<CliExitCode>
{
    public override async Task<CliExitCode> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IAnsiConsole console = context.GetAnsiConsole(WritingTo.Output);

        console.MarkupLine($"[bold {FshConstants.AccentColor}]{CliStrings.Doctor_Header}[/]");
        console.WriteLine();

        var checks = new List<DoctorCheck>();

        await console.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse(FshConstants.AccentColor))
            .StartAsync(CliStrings.Doctor_Status_Running, async _ =>
            {
                checks.Add(await CheckDotNetSdkAsync(cancellationToken).ConfigureAwait(false));
                checks.Add(await CheckGitAsync(cancellationToken).ConfigureAwait(false));
                checks.Add(await CheckDockerAsync(cancellationToken).ConfigureAwait(false));
                checks.Add(await CheckFshTemplateAsync(cancellationToken).ConfigureAwait(false));
                checks.Add(CheckPorts());
            }).ConfigureAwait(false);

        // Render results
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn(CliStrings.Doctor_Column_Check)
            .AddColumn(CliStrings.Doctor_Column_Status)
            .AddColumn(CliStrings.Doctor_Column_Details);

        foreach (DoctorCheck check in checks)
        {
            string statusMarkup = check.Status switch
            {
                CheckStatus.Pass => $"[{FshConstants.SuccessColor}]{CliStrings.Doctor_Status_Pass}[/]",
                CheckStatus.Warn => $"[{FshConstants.WarningColor}]{CliStrings.Doctor_Status_Warn}[/]",
                CheckStatus.Fail => $"[{FshConstants.ErrorColor}]{CliStrings.Doctor_Status_Fail}[/]",
                _ => $"[dim]{CliStrings.Doctor_Status_Unknown}[/]"
            };

            table.AddRow(check.Name, statusMarkup, check.Detail.EscapeMarkup());
        }

        console.Write(table);
        console.WriteLine();

        bool hasFailures = checks.Exists(c => c.Status == CheckStatus.Fail);
        bool hasWarnings = checks.Exists(c => c.Status == CheckStatus.Warn);

        if (!hasFailures && !hasWarnings)
        {
            console.MarkupLine($"[{FshConstants.SuccessColor}]{CliStrings.Doctor_AllPassed.EscapeMarkup()}[/]");
        }
        else if (hasFailures)
        {
            console.MarkupLine($"[{FshConstants.ErrorColor}]{CliStrings.Doctor_Failures.EscapeMarkup()}[/]");
        }
        else
        {
            console.MarkupLine($"[{FshConstants.WarningColor}]{CliStrings.Doctor_Warnings.EscapeMarkup()}[/]");
        }

        return hasFailures ? CliExitCode.Failure : CliExitCode.Success;
    }

    private static async Task<DoctorCheck> CheckDotNetSdkAsync(CancellationToken cancellationToken)
    {
        (bool ok, string version) = await ProcessRunner.CaptureAsync("dotnet", "--version", cancellationToken)
            .ConfigureAwait(false);

        if (!ok) return new(CliStrings.Doctor_Check_DotNetSdk, CheckStatus.Fail, CliStrings.Doctor_DotNet_NotFound);

        // Any SDK from 10 up builds the net10.0 solution; a newer major (11, 12, ...) is fine.
        string major = version.Split('.', 2)[0];
        bool supported = int.TryParse(major, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int majorVersion) && majorVersion >= 10;
        return new(CliStrings.Doctor_Check_DotNetSdk, supported ? CheckStatus.Pass : CheckStatus.Fail,
            supported
                ? CliText.Format(CliStrings.Doctor_DotNet_Version, version)
                : CliText.Format(CliStrings.Doctor_DotNet_Unsupported, version));
    }

    private static async Task<DoctorCheck> CheckGitAsync(CancellationToken cancellationToken)
    {
        (bool ok, string version) = await ProcessRunner.CaptureAsync("git", "--version", cancellationToken)
            .ConfigureAwait(false);

        return new(CliStrings.Doctor_Check_Git, ok ? CheckStatus.Pass : CheckStatus.Warn,
            ok ? version : CliStrings.Doctor_Git_NotFound);
    }

    private static async Task<DoctorCheck> CheckDockerAsync(CancellationToken cancellationToken)
    {
        (bool installed, string version) = await ProcessRunner.CaptureAsync("docker", "--version", cancellationToken)
            .ConfigureAwait(false);

        if (!installed)
            return new(CliStrings.Doctor_Check_Docker, CheckStatus.Fail, CliStrings.Doctor_Docker_NotFound);

        (bool running, _) = await ProcessRunner.CaptureAsync("docker", "info", cancellationToken)
            .ConfigureAwait(false);

        if (!running)
            return new(CliStrings.Doctor_Check_Docker, CheckStatus.Warn, CliStrings.Doctor_Docker_NotRunning);

        return new(CliStrings.Doctor_Check_Docker, CheckStatus.Pass, version.Split('\n')[0]);
    }

    private static async Task<DoctorCheck> CheckFshTemplateAsync(CancellationToken cancellationToken)
    {
        string? version = await NuGetClient.GetInstalledTemplateVersionAsync(cancellationToken)
            .ConfigureAwait(false);

        if (version is null)
            return new(CliStrings.Doctor_Check_Template, CheckStatus.Warn,
                CliText.Format(CliStrings.Doctor_Template_NotFound, FshConstants.TemplatePackageId));

        string detail = char.IsDigit(version[0])
            ? CliText.Format(CliStrings.Info_VersionPrefix, version)
            : version;
        return new(CliStrings.Doctor_Check_Template, CheckStatus.Pass, detail);
    }

    private static DoctorCheck CheckPorts()
    {
        int[] ports = [FshConstants.ApiHttpPort, FshConstants.ApiHttpsPort, FshConstants.AspireDashboardPort];
        var inUse = new List<int>();

        TcpConnectionInformation[] connections;
        try
        {
            connections = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections();
        }
        catch
        {
            return new(CliStrings.Doctor_Check_Ports, CheckStatus.Pass, CliStrings.Doctor_Ports_Unknown);
        }

        inUse.AddRange(ports.Where(port =>
            Array.Exists(connections, c => c.LocalEndPoint.Port == port)));

        if (inUse.Count == 0)
            return new(CliStrings.Doctor_Check_Ports, CheckStatus.Pass,
                CliText.Format(CliStrings.Doctor_Ports_Available, string.Join(", ", ports)));

        return new(CliStrings.Doctor_Check_Ports, CheckStatus.Warn,
            CliText.Format(CliStrings.Doctor_Ports_InUse, string.Join(", ", inUse)));
    }

    private sealed record DoctorCheck(string Name, CheckStatus Status, string Detail);

    private enum CheckStatus { Pass, Warn, Fail }
}
