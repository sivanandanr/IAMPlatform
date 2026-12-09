using Microsoft.Extensions.Configuration;

namespace IAM.Tools.LocalSeed;

/// <summary>Entry point (P0-014, DL-126). A named class, not top-level statements, so it doesn't clash with the API's Program in tests.</summary>
internal static class LocalSeedProgram
{
    public static async Task<int> Main(string[] args)
    {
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

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        return await LocalSeedTool.RunAsync(args, configuration, environmentName, Console.Out, TimeProvider.System, cancellation.Token).ConfigureAwait(false);
    }
}
