using AnyCli.Localization;
using FSH.CLI.Resources;

namespace FSH.CLI.Infrastructure;

/// <summary>
/// Applies AnyCli's selected UI and formatting cultures to the generated resource accessors.
/// </summary>
internal static class CliText
{
    private static LocalizationOptions _localization = LocalizationOptions.Default;

    internal static void Configure(LocalizationOptions localization)
    {
        _localization = localization;
        CliStrings.Culture = localization.GetUICulture();
    }

    internal static string Format(string format, params object?[] args) =>
        string.Format(_localization.GetFormatCulture(), format, args);
}
