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

// プロンプトやツールの引数・結果を記録するのは、明示的に有効化され、
// 送信先がループバックのときだけ。
var traceEndpoint =
    builder.Configuration["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"]
    ?? builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];

var captureContent =
    bool.TryParse(
        builder.Configuration["OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT"],
        out var enabled)
    && enabled
    && Uri.TryCreate(
        traceEndpoint,
        UriKind.Absolute,
        out var destination)
    && destination.IsLoopback;

builder.Services.AddOpenTelemetry()
    .UseFunctionsWorkerDefaults()
    .WithTracing(tracing =>
    {
        tracing.AddSource(AgentSource, "DurableTask.Core");
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            tracing.AddOtlpExporter();
        }
    });

var model = new ModelSettings(
    builder.Configuration["AZURE_OPENAI_ENDPOINT"],
    builder.Configuration["AZURE_OPENAI_DEPLOYMENT"]);
builder.Services.AddSingleton(model);

builder.Services.AddSingleton(_ =>
{
    var azureOpenAIClient = new AzureOpenAIClient(
        new Uri(model.Endpoint!),
        new AzureCliCredential());
    return azureOpenAIClient.GetChatClient(model.Deployment!);
});

// どちらの Agent も WeatherFlow から名前で呼び出します。
// Agent 自体の HTTP・MCP トリガーは公開しません。
builder.ConfigureDurableAgents(agents =>
{
    agents.AddAIAgentFactory(
        WeatherFlow.WeatherAgent,
        sp =>
        {
            var chatClient = sp.GetRequiredService<ChatClient>();
            var chatOptions = new ChatOptions
            {
                Instructions =
                    """
                    質問から地名を読み取り、必ず GetForecast ツールで予報を取得してください。
                    地名と予報を日本語の一文で返し、予報を創作しないでください。
                    """,
                // ツール呼び出し時に reasoning_effort を送ると、
                // このモデルの Chat Completions API が拒否します。
                Reasoning = new ReasoningOptions
                {
                    Effort = ReasoningEffort.None
                },
                Tools =
                [
                    AIFunctionFactory.Create(
                        GetForecast,
                        nameof(GetForecast))
                ]
            };
            var agentOptions = new ChatClientAgentOptions
            {
                Name = WeatherFlow.WeatherAgent,
                ChatOptions = chatOptions
            };

            var agent = chatClient.AsAIAgent(agentOptions);
            var tracedAgent = Trace(agent, captureContent);
            return tracedAgent;
        },
        enableHttpTrigger: false,
        enableMcpToolTrigger: false);

    agents.AddAIAgentFactory(
        WeatherFlow.CatAgent,
        sp =>
        {
            var chatClient = sp.GetRequiredService<ChatClient>();
            var instructions =
                """
                あなたは猫の天気キャスターです。
                与えられた予報を変えず、指定された相手に役立つ短い日本語の一言にして、
                語尾に「にゃん」を付けてください。
                """;
            var agent = chatClient.AsAIAgent(
                instructions: instructions,
                name: WeatherFlow.CatAgent);
            var tracedAgent = Trace(agent, captureContent);
            return tracedAgent;
        },
        enableHttpTrigger: false,
        enableMcpToolTrigger: false);
});

builder.Build().Run();

/// <summary>
/// Functions ワーカーの起動時に、天気チャットの Agent、予報ツール、トレースを構成します。
/// </summary>
partial class Program
{
    private const string AgentSource = "WeatherChat.Agents";

    /// <summary>
    /// Agent と、その配下のモデル呼び出しやツール実行をトレースできるようにします。
    /// </summary>
    /// <param name="agent">計測対象の Agent。</param>
    /// <param name="captureContent">
    /// プロンプト・応答本文・ツールの引数と結果も記録するかどうか。
    /// </param>
    /// <returns>OpenTelemetry による計測を追加した Agent。</returns>
    private static AIAgent Trace(AIAgent agent, bool captureContent)
    {
        var tracedAgentBuilder = agent.AsBuilder()
            .UseOpenTelemetry(
                AgentSource,
                configure: telemetry =>
                    telemetry.EnableSensitiveData = captureContent);
        return tracedAgentBuilder.Build();
    }

    /// <summary>
    /// 外部の天気サービスには接続せず、地名に応じたデモ用の予報を返します。
    /// </summary>
    /// <param name="location">天気 Agent が質問から読み取った地名。</param>
    /// <returns>地名に「品川」を含む場合は晴れ、それ以外は雨と伝える予報文。</returns>
    private static string GetForecast(string location)
    {
        var condition = location.Contains(
            "品川",
            StringComparison.Ordinal)
            ? "晴れ"
            : "雨";
        return $"{location}のデモ用予報は{condition}です。";
    }
}
