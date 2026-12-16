using AnyCli.Commands.Registration;
using AnyCli.Help;
using AnyCli.Localization;
using AnyCli.SpectreConsole;
using FSH.CLI.Commands;
using FSH.CLI.Infrastructure;
using FSH.CLI.Resources;
using System.Globalization;

var localization = LocalizationOptions.FromCulture(CultureInfo.CurrentUICulture);
CliText.Configure(localization);

var app = ConsoleAppBuilder.Create()
    .WithName(FshConstants.CliCommandName)
    .WithVersion(CliVersion.Current)
    .ConfigureLocalization(localization)
    .ConfigureHelp(help => help
        .UseLocalizedTextResources(CliStrings.ResourceManager)
        .UseSpectreHelpRenderer())
    .ConfigureErrorHandling(errors => errors
        .UseSpectreErrorWriter()
        .UseExitCode(CliExitCode.Failure))
    .ConfigureCommands<CliExitCode>(commands => commands
        .AddAsyncCommand<NewCommand, NewCommand.Parameters>(
            "new", HelpText.FromResource(nameof(CliStrings.Command_New_Description)))
        .AddAsyncCommand<DoctorCommand>(
            "doctor", HelpText.FromResource(nameof(CliStrings.Command_Doctor_Description)))
        .AddAsyncCommand<InfoCommand>(
            "info", HelpText.FromResource(nameof(CliStrings.Command_Info_Description)))
        .AddAsyncCommand<UpdateCommand>(
            "update", HelpText.FromResource(nameof(CliStrings.Command_Update_Description))))
    .Build();

return await app.RunAsync(args).ConfigureAwait(false);
