using Microsoft.Agents.AI.DurableTask;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;

namespace WeatherWorker;

/// <summary>天気 Agent と猫型 Agent が共通で使う Azure OpenAI の接続設定です。</summary>
/// <param name="Endpoint">Azure OpenAI リソースの HTTPS エンドポイント。</param>
/// <param name="Deployment">そのリソースに作成したモデルのデプロイ名。</param>
public sealed record ModelSettings(string? Endpoint, string? Deployment)
{
    public bool IsConfigured => Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrWhiteSpace(Deployment);
}

/// <summary>
/// 画面が途中経過を表示できるように、オーケストレーションのカスタム状態に
/// 保存する情報です。
/// </summary>
/// <param name="Phase">
/// 返事待ちは <c>WaitingForAudience</c>、回答作成中は <c>Writing</c>。
/// </param>
/// <param name="Forecast">天気 Agent が取得した予報。</param>
/// <param name="Audience">予報を伝える相手。返事を受け取るまでは <see langword="null"/>。</param>
public sealed record Progress(string Phase, string Forecast, string? Audience = null);

/// <summary>
/// 天気 Agent、人からの返事、猫型 Agent を一つの Durable
/// オーケストレーションでつなぎます。
/// </summary>
public static class WeatherFlow
{
    public const string WeatherAgent = "WeatherAgent";
    public const string CatAgent = "CatAgent";
    public const string AudienceEvent = "Audience";

    /// <summary>
    /// 予報を取得し、誰に伝えるかの返事を待って、猫型 Agent にその相手向けの
    /// 一言を依頼します。
    /// </summary>
    /// <param name="context">
    /// 入力の質問、Durable Agent の呼び出し、外部イベントの待機に使う実行コンテキスト。
    /// </param>
    /// <returns>猫型 Agent が予報をもとに作った最終回答。</returns>
    [Function(nameof(WeatherFlow))]
    public static async Task<string> Run(
        [OrchestrationTrigger] TaskOrchestrationContext context)
    {
        // 予報は Durable Agent 経由で取得します。再生時は記録済みの結果を使うため、
        // モデルやツールを呼び直しません。
        var weather = context.GetAgent(WeatherAgent);

        var question = context.GetInput<string>()!;
        var weatherSession = await weather.CreateSessionAsync();
        var weatherResponse = await weather.RunAsync(question, weatherSession);
        var forecast = weatherResponse.Text;

        // UI はこの進捗を読み取り、予報と「誰向けに伝える？」の入力欄を表示する。
        context.SetCustomStatus(new Progress("WaitingForAudience", forecast));

        // 待機中はワーカーを占有しません。
        // 再起動後も、同じ実行 ID 宛ての返事で先に進めます。
        var audience = await context.WaitForExternalEvent<string>(AudienceEvent);
        context.SetCustomStatus(new Progress("Writing", forecast, audience));

        var cat = context.GetAgent(CatAgent);
        var catPrompt =
            $"""
            予報：{forecast}
            伝える相手：{audience}
            """;
        var catSession = await cat.CreateSessionAsync();
        var catResponse = await cat.RunAsync(catPrompt, catSession);
        return catResponse.Text;
    }
}
