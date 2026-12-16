using AnyCli.Commands.Execution;
using AnyCli.SpectreConsole;
using FSH.CLI.Infrastructure;
using FSH.CLI.Resources;
using Spectre.Console;

namespace FSH.CLI.Commands;

public sealed class UpdateCommand : NoParametersAsyncCommand<CliExitCode>
{
    public override async Task<CliExitCode> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IAnsiConsole console = context.GetAnsiConsole(WritingTo.Output);

        console.MarkupLine($"[bold {FshConstants.AccentColor}]{CliStrings.Update_Header}[/]");
        console.WriteLine();

        bool cliSuccess = await RunUpdateStepAsync(
            console,
            CliStrings.Update_Step_Cli,
            "dotnet", $"tool update -g {FshConstants.CliPackageId}",
            cancellationToken).ConfigureAwait(false);

        bool templateSuccess = await RunUpdateStepAsync(
            console,
            CliStrings.Update_Step_Template,
            "dotnet", $"new install {FshConstants.TemplatePackageId}",
            cancellationToken).ConfigureAwait(false);

        console.WriteLine();

        bool allSuccess = cliSuccess && templateSuccess;
        if (allSuccess)
        {
            console.MarkupLine($"[{FshConstants.SuccessColor}]{CliStrings.Update_AllComplete.EscapeMarkup()}[/]");
        }
        else
        {
            console.MarkupLine($"[{FshConstants.WarningColor}]{CliStrings.Update_SomeFailed.EscapeMarkup()}[/]");
        }

        return allSuccess ? CliExitCode.Success : CliExitCode.Failure;
    }

    private static async Task<bool> RunUpdateStepAsync(
        IAnsiConsole console,
        string description,
        string command,
        string arguments,
        CancellationToken cancellationToken)
    {
        return await console.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse(FshConstants.AccentColor))
            .StartAsync(description, async _ =>
            {
                int exitCode = await ProcessRunner.RunAsync(
                    command, arguments, console,
                    showOutput: false,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (exitCode == 0)
                {
                    console.MarkupLine($"  [{FshConstants.SuccessColor}]{CliText.Format(CliStrings.Update_Step_Done, description.EscapeMarkup())}[/]");
                    return true;
                }

                console.MarkupLine($"  [{FshConstants.ErrorColor}]{CliText.Format(CliStrings.Update_Step_Failed, description.EscapeMarkup(), exitCode)}[/]");
                return false;
            }).ConfigureAwait(false);
    }
}
