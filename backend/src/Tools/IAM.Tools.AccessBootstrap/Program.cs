using Microsoft.Extensions.Configuration;

namespace IAM.Tools.AccessBootstrap;

/// <summary>Entry point. A named class (not top-level statements) so it doesn't clash with the API's Program in tests.</summary>
internal static class AccessBootstrapProgram
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        IConfiguration configuration;
        try
        {
            configuration = BootstrapConfiguration.Build(
                Environment.GetEnvironmentVariable(BootstrapConfiguration.EnvironmentVariable),
                builder => builder.AddEnvironmentVariables());
        }
        catch (InvalidOperationException ex)
        {
            // DL-124b: the message names the setting and the kind of source, never a value.
            await Console.Out.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return BootstrapTool.Failed;
        }

        return await BootstrapTool.RunAsync(args, configuration, Console.Out, cancellation.Token).ConfigureAwait(false);
    }
}
