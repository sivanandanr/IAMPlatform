using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// Entry point (P0-014, DL-126, DL-127): <c>setup</c> makes an empty local database ready and seeds it; anything else is the seed alone.
/// A named class, not top-level statements, so it doesn't clash with the API's Program in tests.
/// </summary>
internal static class LocalSeedProgram
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        if (args is ["setup", .. var setupArgs])
        {
            // Environment variables only: scripts/local-up passes the provider and the compose administrator password for this run.
            var setupConfiguration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
            return await LocalSetupTool.RunAsync(
                setupArgs,
                setupConfiguration,
                Environment.GetEnvironmentVariable(LocalSetupTool.EnvironmentVariable),
                Console.Out,
                TimeProvider.System,
                PathHelper.GetSecretsPathFromSecretsId,
                cancellation.Token).ConfigureAwait(false);
        }

        var environmentName = Environment.GetEnvironmentVariable(LocalSeedTool.EnvironmentVariable);
        IConfiguration configuration;
        try
        {
            configuration = LocalSeedTool.Configure(environmentName);
        }
        catch (InvalidOperationException ex)
        {
            // DL-124: names the setting, never its value.
            await Console.Out.WriteLineAsync($"Refused: {ex.Message} Nothing was changed.").ConfigureAwait(false);
            return LocalSeedTool.Refused;
        }

        return await LocalSeedTool.RunAsync(args, configuration, environmentName, Console.Out, TimeProvider.System, cancellation.Token).ConfigureAwait(false);
    }
}
