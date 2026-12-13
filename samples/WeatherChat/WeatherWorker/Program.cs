using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AzureFunctions;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenAI.Chat;
using OpenTelemetry;
using OpenTelemetry.Trace;
using WeatherWorker;

var builder = FunctionsApplication.CreateBuilder(args);
builder.ConfigureFunctionsWebApplication();
const string agentSource = "WeatherChat.Agents";
var traceEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"]
    ?? builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var captureContent = bool.TryParse(builder.Configuration["OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT"], out var enabled)
    && enabled && Uri.TryCreate(traceEndpoint, UriKind.Absolute, out var destination) && destination.IsLoopback;
builder.Services.AddOpenTelemetry()
    .UseFunctionsWorkerDefaults()
    .WithTracing(tracing =>
    {
        tracing.AddSource(agentSource, "DurableTask.Core");
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            tracing.AddOtlpExporter();
    });
var model = new ModelSettings(builder.Configuration["AZURE_OPENAI_ENDPOINT"],
    builder.Configuration["AZURE_OPENAI_DEPLOYMENT"]);
builder.Services.AddSingleton(model);
builder.Services.AddSingleton(_ => new AzureOpenAIClient(new Uri(model.Endpoint!), new AzureCliCredential())
    .GetChatClient(model.Deployment!));
builder.ConfigureDurableAgents(agents =>
{
    agents.AddAIAgentFactory(WeatherFlow.WeatherAgent, sp => Trace(sp.GetRequiredService<ChatClient>().AsAIAgent(
        instructions: "質問から地名を読み取り、必ず GetForecast ツールで予報を取得してください。地名と予報を日本語の一文で返し、予報を創作しないでください。",
        name: WeatherFlow.WeatherAgent, tools: [AIFunctionFactory.Create(GetForecast, nameof(GetForecast))])),
        enableHttpTrigger: false, enableMcpToolTrigger: false);
    agents.AddAIAgentFactory(WeatherFlow.CatAgent, sp => Trace(sp.GetRequiredService<ChatClient>().AsAIAgent(
        instructions: "あなたは猫の天気キャスターです。与えられた予報を変えず、指定された相手に役立つ短い日本語の一言にして、語尾に「にゃん」を付けてください。",
        name: WeatherFlow.CatAgent)), enableHttpTrigger: false, enableMcpToolTrigger: false);
});
builder.Build().Run();

AIAgent Trace(AIAgent agent) => agent.AsBuilder()
    .UseOpenTelemetry(agentSource, configure: telemetry => telemetry.EnableSensitiveData = captureContent)
    .Build();

static string GetForecast(string location) =>
    $"{location}のデモ用予報は{(location.Contains("品川", StringComparison.Ordinal) ? "晴れ" : "雨")}です。";
