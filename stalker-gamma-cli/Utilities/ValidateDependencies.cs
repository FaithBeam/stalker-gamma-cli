using Stalker.Gamma.Services;

namespace stalker_gamma_cli.Utilities;

public static class ValidateDependencies
{
    /// <exception cref="CommandValidationException">A native dependency wasn't found</exception>
    public static void Validate(UtilitiesReady utilitiesReady)
    {
        if (!utilitiesReady.IsReady)
        {
            throw new CommandValidationException(
                $"""
                Dependency not found:
                {utilitiesReady.NotReadyReason}
                """
            );
        }
    }

    /// <summary>
    /// For commands that read the GAMMA repos or hash files, but don't need 7-Zip
    /// </summary>
    /// <exception cref="CommandValidationException">OpenSSL wasn't found</exception>
    public static void ValidateOpenSsl()
    {
        if (!GitOpenSsl.IsAvailable)
        {
            throw new CommandValidationException(
                $"""
                Dependency not found:
                {GitOpenSsl.MissingMessage}
                """
            );
        }
    }
}
