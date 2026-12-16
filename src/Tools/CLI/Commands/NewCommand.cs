using System.Security.Cryptography;
using AnyCli.Commands.Execution;
using AnyCli.Help;
using AnyCli.Parameters.Arguments;
using AnyCli.Parameters.Options;
using AnyCli.SpectreConsole;
using FSH.CLI.Infrastructure;
using FSH.CLI.Resources;
using Spectre.Console;

namespace FSH.CLI.Commands;

public sealed partial class NewCommand : IAsyncCommand<NewCommand.Parameters, CliExitCode>
{
    public sealed partial record Parameters
    {
        [OptionalArgument(0)]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_Name))]
        public string? Name { get; init; }

        [Option("--output", "-o")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_Output))]
        public string? Output { get; init; }

        [Option("--no-aspire")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_NoAspire))]
        public bool NoAspire { get; init; }

        [Option("--no-frontend")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_NoFrontend))]
        public bool NoFrontend { get; init; }

        [Option("--no-agents")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_NoAgents))]
        public bool NoAgents { get; init; }

        [Option("--skip-install")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_SkipInstall))]
        public bool SkipInstall { get; init; }

        [Option("--non-interactive")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_NonInteractive))]
        public bool NonInteractive { get; init; }

        [Option("--git")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_InitGit))]
        public bool InitGit { get; init; } = true;

        [Option("--dry-run")]
        [HelpDescription(ResourceKey = nameof(CliStrings.New_Parameter_DryRun))]
        public bool DryRun { get; init; }
    }

    public async Task<CliExitCode> ExecuteAsync(
        CommandContext context,
        Parameters parameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parameters);

        IAnsiConsole console = context.GetAnsiConsole(WritingTo.Output);

        PrintBanner(console);

        // 1. Gather inputs (interactive or from arguments)
        string name = await ResolveNameAsync(console, parameters, cancellationToken).ConfigureAwait(false);

        string? validationError = ProjectNameValidator.Validate(name);
        if (validationError is not null)
        {
            console.MarkupLine($"[{FshConstants.ErrorColor}]{validationError.EscapeMarkup()}[/]");
            return CliExitCode.Failure;
        }

        bool aspire = await ResolveAspireAsync(console, parameters, cancellationToken).ConfigureAwait(false);

        bool frontend = await ResolveFrontendAsync(console, parameters, cancellationToken).ConfigureAwait(false);

        bool agents = !parameters.NoAgents;

        string output = parameters.Output ?? Path.GetFullPath(name);

        // 2. Check for existing directory
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            console.MarkupLine($"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_DirectoryExists, output.EscapeMarkup())}[/]");

            if (parameters.NonInteractive)
            {
                console.MarkupLine($"[{FshConstants.ErrorColor}]{CliStrings.New_DirectoryExistsHint.EscapeMarkup()}[/]");
                return CliExitCode.Failure;
            }

            bool overwrite = await new ConfirmationPrompt(CliStrings.New_OverwritePrompt) { DefaultValue = false }
                .ShowAsync(console, cancellationToken).ConfigureAwait(false);

            if (!overwrite) return CliExitCode.Failure;
        }

        // 3. Print summary
        PrintSummary(console, name, aspire, frontend, agents, output, parameters.DryRun);

        if (parameters.DryRun)
        {
            console.MarkupLine($"[{FshConstants.DimColor}]{CliStrings.New_DryRunComplete.EscapeMarkup()}[/]");
            return CliExitCode.Success;
        }

        // 4. Ensure template is installed
        if (!await EnsureTemplateInstalledAsync(console, cancellationToken).ConfigureAwait(false))
            return CliExitCode.Failure;

        // 5. Scaffold project
        int result = await ScaffoldProjectAsync(console, name, aspire, frontend, agents, output, cancellationToken).ConfigureAwait(false);
        if (result != 0)
        {
            console.MarkupLine($"[{FshConstants.ErrorColor}]{CliStrings.New_ScaffoldFailed.EscapeMarkup()}[/]");
            return CliExitCode.Failure;
        }

        // 6. Generate per-project dev secrets + a ready-to-run docker-compose .env
        GenerateDevSecrets(name, output);
        bool dockerEnvReady = GenerateDockerEnv(output);

        // 7. Install frontend dependencies (npm install in both React apps)
        if (frontend && !parameters.SkipInstall)
        {
            await InstallFrontendAsync(console, output, cancellationToken).ConfigureAwait(false);
        }

        // 8. Initialize git (after files settle, so the initial commit is complete)
        if (parameters.InitGit)
        {
            await InitGitRepoAsync(console, output, cancellationToken).ConfigureAwait(false);
        }

        // 9. Check for CLI updates (non-blocking, best-effort)
        await CheckForUpdatesAsync(console, cancellationToken).ConfigureAwait(false);

        // 10. Print next steps
        PrintNextSteps(console, name, aspire, frontend, parameters.SkipInstall, dockerEnvReady);

        return CliExitCode.Success;
    }

    private static void PrintBanner(IAnsiConsole console)
    {
        console.Write(new FigletText(FshConstants.CliCommandName).Color(Color.DodgerBlue1));
        console.MarkupLine($"[bold]{CliStrings.New_Banner_Subtitle.EscapeMarkup()}[/]");
        console.WriteLine();
    }

    private static async Task<string> ResolveNameAsync(
        IAnsiConsole console,
        Parameters parameters,
        CancellationToken cancellationToken)
    {
        if (parameters.Name is not null) return parameters.Name;

        if (parameters.NonInteractive)
            throw new InvalidOperationException(CliStrings.New_NameRequired);

        return await new TextPrompt<string>($"[{FshConstants.AccentColor}]{CliStrings.New_ProjectNamePrompt}[/]")
            .Validate(input =>
            {
                string? error = ProjectNameValidator.Validate(input);
                return error is null
                    ? ValidationResult.Success()
                    : ValidationResult.Error(error);
            })
            .ShowAsync(console, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ResolveAspireAsync(
        IAnsiConsole console,
        Parameters parameters,
        CancellationToken cancellationToken)
    {
        if (parameters.NoAspire) return false;
        if (parameters.NonInteractive) return true;

        return await new ConfirmationPrompt($"[{FshConstants.AccentColor}]{CliStrings.New_IncludeAspirePrompt}[/]")
        { DefaultValue = true }
            .ShowAsync(console, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ResolveFrontendAsync(
        IAnsiConsole console,
        Parameters parameters,
        CancellationToken cancellationToken)
    {
        if (parameters.NoFrontend) return false;
        if (parameters.NonInteractive) return true;

        return await new ConfirmationPrompt($"[{FshConstants.AccentColor}]{CliStrings.New_IncludeFrontendPrompt}[/]")
        { DefaultValue = true }
            .ShowAsync(console, cancellationToken).ConfigureAwait(false);
    }

    private static void PrintSummary(
        IAnsiConsole console,
        string name,
        bool aspire,
        bool frontend,
        bool agents,
        string output,
        bool dryRun)
    {
        console.WriteLine();

        string mode = dryRun ? $" [{FshConstants.WarningColor}]{CliStrings.New_Summary_DryRun}[/]" : "";
        console.MarkupLine($"[bold]{CliStrings.New_Summary_Heading}[/] {name.EscapeMarkup()}{mode}");
        console.MarkupLine($"  [{FshConstants.DimColor}]{CliStrings.New_Summary_Aspire}[/]    {(aspire ? CliStrings.New_Summary_Yes : CliStrings.New_Summary_No)}");
        console.MarkupLine($"  [{FshConstants.DimColor}]{CliStrings.New_Summary_Frontend}[/]  {(frontend ? CliStrings.New_Summary_FrontendYes : CliStrings.New_Summary_No)}");
        console.MarkupLine($"  [{FshConstants.DimColor}]{CliStrings.New_Summary_AiGuides}[/] {(agents ? CliStrings.New_Summary_AiGuidesYes : CliStrings.New_Summary_No)}");
        console.MarkupLine($"  [{FshConstants.DimColor}]{CliStrings.New_Summary_Output}[/]    {output.EscapeMarkup()}");
        console.WriteLine();
    }

    private static async Task<bool> EnsureTemplateInstalledAsync(
        IAnsiConsole console,
        CancellationToken cancellationToken)
    {
        // The CLI passes template parameters that only exist from its own version on (e.g. 10.0.0
        // has no --agents), so an older installed template fails the scaffold. Install the
        // template that matches this CLI when it's missing or older. A folder install ("local")
        // or a newer template is left alone.
        string cliVersion = CliVersion.Current;
        string? installed = await NuGetClient.GetInstalledTemplateVersionAsync(cancellationToken)
            .ConfigureAwait(false);

        if (installed == "local") return true;
        if (installed is not null && !VersionComparer.IsNewer(cliVersion, installed)) return true;

        bool pinnable = cliVersion.Length > 0 && char.IsDigit(cliVersion[0]);
        string package = pinnable
            ? $"{FshConstants.TemplatePackageId}::{cliVersion}"
            : FshConstants.TemplatePackageId;

        console.MarkupLine(installed is null
            ? $"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_Template_NotFound, package.EscapeMarkup())}[/]"
            : $"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_Template_Older, installed.EscapeMarkup(), package.EscapeMarkup())}[/]");

        await ProcessRunner.RunAsync(
            "dotnet", $"new install {package}", console, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        // Verify by version, not exit code (workload warnings can make it non-zero).
        string? nowInstalled = await NuGetClient.GetInstalledTemplateVersionAsync(cancellationToken)
            .ConfigureAwait(false);
        bool ok = nowInstalled is not null
            && (nowInstalled == "local" || !VersionComparer.IsNewer(cliVersion, nowInstalled));

        if (!ok)
        {
            console.MarkupLine($"[{FshConstants.ErrorColor}]{CliText.Format(CliStrings.New_Template_InstallFailed, package.EscapeMarkup())}[/]");
        }

        return ok;
    }

    private static async Task<int> ScaffoldProjectAsync(
        IAnsiConsole console,
        string name,
        bool aspire,
        bool frontend,
        bool agents,
        string output,
        CancellationToken cancellationToken)
    {
        (int exitCode, string log) = await console.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse(FshConstants.AccentColor))
            .StartAsync(CliStrings.New_Status_Scaffolding, async _ =>
            {
                string aspireFlag = aspire ? "true" : "false";
                string frontendFlag = frontend ? "true" : "false";
                string agentsFlag = agents ? "true" : "false";
                string args = $"new {FshConstants.TemplateShortName} -n {name} -o \"{output}\" --aspire {aspireFlag} --frontend {frontendFlag} --agents {agentsFlag} --force";
                string dotnetNewOutput = (await ProcessRunner.RunQuietAsync("dotnet", args, cancellationToken)
                    .ConfigureAwait(false)).output;

                // dotnet new may return non-zero due to workload warnings even on success.
                // Verify by checking if the output directory was populated.
                string slnxPath = Path.Combine(output, "src", $"{name}.slnx");
                if (File.Exists(slnxPath))
                    return (0, dotnetNewOutput);

                // Fallback: check if any .slnx exists (template may have different naming)
                bool anySolution = Directory.Exists(Path.Combine(output, "src"))
                    && Directory.GetFiles(Path.Combine(output, "src"), "*.slnx").Length > 0;

                return (anySolution ? 0 : 1, dotnetNewOutput);
            }).ConfigureAwait(false);

        if (exitCode != 0 && log.Length > 0)
        {
            // The scaffold runs quietly; on failure show what dotnet new said.
            foreach (string line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                console.MarkupLine($"  [{FshConstants.ErrorColor}]{line.TrimEnd().EscapeMarkup()}[/]");
        }

        return exitCode;
    }

    private static async Task InitGitRepoAsync(
        IAnsiConsole console,
        string output,
        CancellationToken cancellationToken)
    {
        if (Directory.Exists(Path.Combine(output, ".git")))
            return;

        await console.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse(FshConstants.AccentColor))
            .StartAsync(CliStrings.New_Status_InitializingGit, async _ =>
            {
                await ProcessRunner.RunAsync("git", "init", console, output, showOutput: false, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                // Force the initial branch to main on every git version via symbolic-ref on the
                // unborn HEAD, regardless of the user's configured default-branch setting.
                await ProcessRunner.RunAsync("git", "symbolic-ref HEAD refs/heads/main", console, output, showOutput: false, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                await ProcessRunner.RunAsync("git", "add -A", console, output, showOutput: false, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                await ProcessRunner.RunAsync(
                    "git",
                    $"commit -m \"{CliStrings.New_Git_InitialCommit}\"",
                    console,
                    output,
                    showOutput: false,
                    cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    private static async Task InstallFrontendAsync(
        IAnsiConsole console,
        string output,
        CancellationToken cancellationToken)
    {
        foreach (string app in (string[])["admin", "dashboard"])
        {
            string appDir = Path.Combine(output, "clients", app);
            if (!Directory.Exists(appDir)) continue;

            await console.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse(FshConstants.AccentColor))
                .StartAsync(CliText.Format(CliStrings.New_Status_InstallingNpm, app), async _ =>
                {
                    try
                    {
                        int code = await RunNpmAsync(console, "install --no-audit --no-fund", appDir, cancellationToken)
                            .ConfigureAwait(false);
                        if (code != 0)
                            console.MarkupLine($"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_Npm_InstallFailed, app).EscapeMarkup()}[/]");
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
                    {
                        console.MarkupLine($"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_Npm_NotFound, app).EscapeMarkup()}[/]");
                    }
                }).ConfigureAwait(false);
        }
    }

    // npm is a batch shim (npm.cmd) on Windows, so it can't be launched directly via
    // CreateProcess (UseShellExecute=false); route it through cmd.exe there.
    private static Task<int> RunNpmAsync(IAnsiConsole console, string args, string workingDirectory, CancellationToken cancellationToken)
    {
        return OperatingSystem.IsWindows()
            ? ProcessRunner.RunAsync("cmd.exe", $"/c npm {args}", console, workingDirectory, showOutput: false, cancellationToken: cancellationToken)
            : ProcessRunner.RunAsync("npm", args, console, workingDirectory, showOutput: false, cancellationToken: cancellationToken);
    }

    // Replace the shared dev signing-key placeholder with a unique per-project key so two
    // freshly scaffolded projects never mint interchangeable tokens in development.
    private static void GenerateDevSecrets(string name, string output)
    {
        string appsettingsDev = Path.Combine(output, "src", "Host", $"{name}.Api", "appsettings.Development.json");
        if (!File.Exists(appsettingsDev)) return;

        const string placeholder = "fsh-dev-only-do-not-use-in-prod-32+chars-min";
        string content = File.ReadAllText(appsettingsDev);
        if (!content.Contains(placeholder, StringComparison.Ordinal)) return;

        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        File.WriteAllText(appsettingsDev, content.Replace(placeholder, key, StringComparison.Ordinal));
    }

    // Generate deploy/docker/.env from .env.example with strong random secrets so compose
    // works without hand-filling 8 secrets; .env is git-ignored so the initial commit skips them.
    private static bool GenerateDockerEnv(string output)
    {
        string dockerDir = Path.Combine(output, "deploy", "docker");
        string examplePath = Path.Combine(dockerDir, ".env.example");
        string envPath = Path.Combine(dockerDir, ".env");
        if (!File.Exists(examplePath) || File.Exists(envPath)) return false;

        var overrides = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["JWT_SIGNING_KEY"] = GenerateSecret(48),
            ["SEED_ADMIN_PASSWORD"] = GenerateSecret(20),
            ["HANGFIRE_USERNAME"] = "admin",
            ["HANGFIRE_PASSWORD"] = GenerateSecret(20),
            ["POSTGRES_PASSWORD"] = GenerateSecret(24),
            ["REDIS_PASSWORD"] = GenerateSecret(24),
            ["RUSTFS_ACCESS_KEY"] = "rustfsadmin",
            ["RUSTFS_SECRET_KEY"] = GenerateSecret(24),
            // Local-working defaults: the compose stack publishes these host ports.
            ["FSH_API_URL"] = "http://localhost:8080",
            ["FSH_ADMIN_URL"] = "http://localhost:8081",
            ["FSH_DASHBOARD_URL"] = "http://localhost:8082",
            ["FSH_S3_PUBLIC_URL"] = "http://localhost:9000"
        };

        string[] lines = File.ReadAllLines(examplePath);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.TrimStart().StartsWith('#')) continue;
            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            string key = line[..eq];
            if (overrides.TryGetValue(key, out string? value))
                lines[i] = $"{key}={value}";
        }

        File.WriteAllLines(envPath, lines);
        return true;
    }

    // Strong, connection-string-safe secret: guaranteed upper/lower/digit/special,
    // drawn from an unambiguous alphabet (no 0/O/1/l/I, no quotes or ; + / = chars).
    private static string GenerateSecret(int length)
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnpqrstuvwxyz";
        const string digit = "23456789";
        const string special = "-_.!";
        string all = upper + lower + digit + special;

        var chars = new char[length];
        chars[0] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[1] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[2] = digit[RandomNumberGenerator.GetInt32(digit.Length)];
        chars[3] = special[RandomNumberGenerator.GetInt32(special.Length)];
        for (int i = 4; i < length; i++)
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];

        // Fisher-Yates shuffle so the guaranteed-class chars aren't always first.
        for (int i = length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    private static async Task CheckForUpdatesAsync(
        IAnsiConsole console,
        CancellationToken cancellationToken)
    {
        try
        {
            string? latest = await NuGetClient.GetLatestVersionAsync(
                FshConstants.CliPackageId, cancellationToken).ConfigureAwait(false);

            string currentVersion = typeof(NewCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            if (VersionComparer.IsNewer(latest, currentVersion))
            {
                console.WriteLine();
                console.MarkupLine($"[{FshConstants.WarningColor}]{CliText.Format(CliStrings.New_Update_Available, latest ?? string.Empty, currentVersion).EscapeMarkup()}[/]");
                console.MarkupLine($"[{FshConstants.DimColor}]{CliStrings.New_Update_Hint.EscapeMarkup()}[/]");
            }
        }
        catch
        {
            // Update check is best-effort — never block project creation
        }
    }

    private static void PrintNextSteps(
        IAnsiConsole console,
        string name,
        bool aspire,
        bool frontend,
        bool skipInstall,
        bool dockerEnvReady)
    {
        console.WriteLine();
        console.Write(new Rule($"[{FshConstants.SuccessColor}]{CliStrings.New_Success}[/]").RuleStyle(FshConstants.SuccessColor));
        console.WriteLine();

        string runProject = aspire
            ? $"src/Host/{name}.AppHost"
            : $"src/Host/{name}.Api";

        var tree = new Tree($"[bold {FshConstants.AccentColor}]{CliStrings.New_NextSteps_Title}[/]");
        tree.AddNode($"[bold]{CliText.Format(CliStrings.New_NextSteps_Cd, name).EscapeMarkup()}[/]");
        tree.AddNode($"[bold]{CliText.Format(CliStrings.New_NextSteps_Run, runProject).EscapeMarkup()}[/]");

        if (aspire)
        {
            tree.AddNode($"[dim]{CliText.Format(CliStrings.New_NextSteps_AspireDashboard, FshConstants.AspireDashboardPort).EscapeMarkup()}[/]");
            if (frontend)
                tree.AddNode($"[dim]{CliStrings.New_NextSteps_AspireFrontend.EscapeMarkup()}[/]");
        }
        else if (frontend)
        {
            tree.AddNode($"[bold]{CliStrings.New_NextSteps_AdminApp.EscapeMarkup()}[/]");
            tree.AddNode($"[bold]{CliStrings.New_NextSteps_DashboardApp.EscapeMarkup()}[/]");
        }

        if (frontend && skipInstall)
            tree.AddNode($"[yellow]{CliStrings.New_NextSteps_NpmInstallHint.EscapeMarkup()}[/]");

        tree.AddNode($"[dim]{CliText.Format(CliStrings.New_NextSteps_ApiDocs, FshConstants.ApiHttpsPort).EscapeMarkup()}[/]");
        tree.AddNode($"[dim]{CliText.Format(CliStrings.New_NextSteps_HealthCheck, FshConstants.ApiHttpsPort).EscapeMarkup()}[/]");

        if (dockerEnvReady)
            tree.AddNode($"[dim]{CliStrings.New_NextSteps_SelfHost.EscapeMarkup()}[/]");

        tree.AddNode($"[dim]{CliText.Format(CliStrings.New_NextSteps_Documentation, FshConstants.DocsUrl).EscapeMarkup()}[/]");

        console.Write(tree);
        console.WriteLine();
    }
}
