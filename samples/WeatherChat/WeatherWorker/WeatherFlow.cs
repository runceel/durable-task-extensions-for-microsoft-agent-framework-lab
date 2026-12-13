using Microsoft.Agents.AI.DurableTask;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;

namespace WeatherWorker;

public sealed record ModelSettings(string? Endpoint, string? Deployment)
{
    public bool IsConfigured => Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrWhiteSpace(Deployment);
}

public sealed record Progress(string Phase, string Forecast, string? Audience = null);

public static class WeatherFlow
{
    public const string WeatherAgent = "WeatherAgent";
    public const string CatAgent = "CatAgent";
    public const string AudienceEvent = "Audience";

    [Function(nameof(WeatherFlow))]
    public static async Task<string> Run([OrchestrationTrigger] TaskOrchestrationContext context)
    {
        var weather = context.GetAgent(WeatherAgent);
        var forecast = (await weather.RunAsync(context.GetInput<string>()!, await weather.CreateSessionAsync())).Text;
        context.SetCustomStatus(new Progress("WaitingForAudience", forecast));

        var audience = await context.WaitForExternalEvent<string>(AudienceEvent);
        context.SetCustomStatus(new Progress("Writing", forecast, audience));
        var cat = context.GetAgent(CatAgent);
        return (await cat.RunAsync($"予報：{forecast}\n伝える相手：{audience}", await cat.CreateSessionAsync())).Text;
    }
}
