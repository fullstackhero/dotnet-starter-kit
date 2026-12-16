using AnyCli.Commands.Execution;
using AnyCli.SpectreConsole;
using FSH.CLI.Infrastructure;
using FSH.CLI.Resources;
using Spectre.Console;

namespace FSH.CLI.Commands;

public sealed class InfoCommand : NoParametersAsyncCommand<CliExitCode>
{
    public override async Task<CliExitCode> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IAnsiConsole console = context.GetAnsiConsole(WritingTo.Output);
        string currentVersion = CliVersion.Current;

        console.MarkupLine($"[bold {FshConstants.AccentColor}]{CliStrings.Info_Header}[/]");
        console.WriteLine();

        var table = new Table()
            .Border(TableBorder.Rounded)
            .HideHeaders()
            .AddColumn(CliStrings.Info_Column_Key)
            .AddColumn(CliStrings.Info_Column_Value);

        table.AddRow(CliStrings.Info_Row_CliVersion, $"[bold]{currentVersion.EscapeMarkup()}[/]");

        // Run NuGet + template checks in parallel
        Task<string?> latestCliTask = NuGetClient.GetLatestVersionAsync(FshConstants.CliPackageId, cancellationToken);
        Task<string?> templateVersionTask = NuGetClient.GetInstalledTemplateVersionAsync(cancellationToken);
        Task<string?> latestTemplateTask = NuGetClient.GetLatestVersionAsync(FshConstants.TemplatePackageId, cancellationToken);
        Task<(bool, string)> sdkTask = ProcessRunner.CaptureAsync("dotnet", "--version", cancellationToken);

        await Task.WhenAll(latestCliTask, templateVersionTask, latestTemplateTask, sdkTask).ConfigureAwait(false);

        string? latestCli = await latestCliTask.ConfigureAwait(false);
        string? templateVersion = await templateVersionTask.ConfigureAwait(false);
        string? latestTemplate = await latestTemplateTask.ConfigureAwait(false);
        (bool sdkOk, string sdkVersion) = await sdkTask.ConfigureAwait(false);

        // Latest CLI
        if (latestCli is not null)
        {
            bool updateAvailable = VersionComparer.IsNewer(latestCli, currentVersion);
            table.AddRow(CliStrings.Info_Row_LatestCli, updateAvailable
                ? $"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.Info_UpdateAvailable, latestCli.EscapeMarkup())}[/]"
                : $"[{FshConstants.SuccessColor}]{CliText.Format(CliStrings.Info_UpToDate, latestCli.EscapeMarkup())}[/]");
        }
        else
        {
            table.AddRow(CliStrings.Info_Row_LatestCli, $"[{FshConstants.DimColor}]{CliStrings.Info_CouldNotCheck}[/]");
        }

        // Template version
        string templateDisplay;
        if (templateVersion is null)
            templateDisplay = $"[{FshConstants.DimColor}]{CliStrings.Info_NotInstalled}[/]";
        else
            templateDisplay = char.IsDigit(templateVersion[0])
                ? CliText.Format(CliStrings.Info_VersionPrefix, templateVersion.EscapeMarkup())
                : templateVersion.EscapeMarkup();
        table.AddRow(CliStrings.Info_Row_Template, templateDisplay);

        if (latestTemplate is not null)
        {
            bool updateAvailable = VersionComparer.IsNewer(latestTemplate, templateVersion);
            table.AddRow(CliStrings.Info_Row_LatestTemplate, updateAvailable
                ? $"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.Info_LatestTemplate_UpdateAvailable, latestTemplate.EscapeMarkup())}[/]"
                : $"[{FshConstants.SuccessColor}]{CliText.Format(CliStrings.Info_LatestTemplate_UpToDate, latestTemplate.EscapeMarkup())}[/]");
        }

        // .NET SDK
        if (sdkOk)
        {
            table.AddRow(CliStrings.Info_Row_DotNetSdk, CliText.Format(CliStrings.Info_SdkVersion, sdkVersion.EscapeMarkup()));
        }

        // Links
        table.AddRow(CliStrings.Info_Row_Documentation, $"[link={FshConstants.DocsUrl}]{FshConstants.DocsUrl}[/]");
        table.AddRow(CliStrings.Info_Row_ReleaseNotes, $"[link={FshConstants.ReleaseNotesUrl}]{FshConstants.ReleaseNotesUrl}[/]");

        console.Write(table);
        console.WriteLine();

        return CliExitCode.Success;
    }
}
