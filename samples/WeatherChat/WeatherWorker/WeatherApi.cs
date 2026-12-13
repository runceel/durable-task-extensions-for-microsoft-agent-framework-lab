using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Client;

namespace WeatherWorker;

/// <summary>画面から天気チャットを開始し、実行 ID を使って進捗を取得したり返事を送ったりするための HTTP API です。</summary>
/// <param name="model">実行を受け付ける前に確認する Azure OpenAI の接続設定。</param>
public sealed class WeatherApi(ModelSettings model)
{
    /// <summary>質問と返事に共通の形式で、テキスト本文を最大 500 文字まで読み取ります。</summary>
    /// <param name="request">入力を本文に含む HTTP リクエスト。</param>
    /// <returns>前後の空白を除いた本文。元の本文が 0 文字または 500 文字超なら <see langword="null"/>。</returns>
    private static async Task<string?> MessageAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        // 上限より1文字多く読むことで、長い本文をすべて読み込まずに上限超過を判定する。
        var chars = new char[501];
        var length = await reader.ReadBlockAsync(chars.AsMemory(), request.HttpContext.RequestAborted);
        return length is > 0 and <= 500 ? new string(chars, 0, length).Trim() : null;
    }

    /// <summary>質問を受け付け、新しい天気チャットの実行を予約します。</summary>
    /// <param name="req">天気についての質問を本文に含むリクエスト。</param>
    /// <param name="client">オーケストレーションを開始する Durable Task クライアント。</param>
    /// <returns>受付時は実行 ID と照会先を含む 202、入力不備なら 400、モデル設定が不足または不正なら 503。</returns>
    [Function("StartWeather")]
    public async Task<IActionResult> Start(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "runs")] HttpRequest req,
        [DurableClient] DurableTaskClient client)
    {
        if (!model.IsConfigured)
            return new ObjectResult("Azure OpenAI の接続先とデプロイ名を設定してください。") { StatusCode = 503 };
        var message = await MessageAsync(req);
        if (string.IsNullOrWhiteSpace(message)) return new BadRequestObjectResult("質問は1～500文字で入力してください。");
        // 人の返事まで HTTP 接続を開いておかず、状態の照会と返事の送信に使う実行 ID を返す。
        var id = await client.ScheduleNewOrchestrationInstanceAsync(nameof(WeatherFlow), message);
        return new AcceptedResult($"/api/runs/{id}", new { id });
    }

    /// <summary>指定した実行の質問、途中経過、最終回答を画面向けに取得します。</summary>
    /// <param name="req">状態を照会するリクエスト。切断時は取得処理も取り消します。</param>
    /// <param name="id">開始時に返された実行 ID。</param>
    /// <param name="client">実行状態を読み取る Durable Task クライアント。</param>
    /// <returns>実行状態を含む 200。対象の天気チャットが見つからなければ 404。</returns>
    [Function("GetWeather")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "runs/{id}")] HttpRequest req, string id,
        [DurableClient] DurableTaskClient client)
    {
        var run = await client.GetInstanceAsync(id, getInputsAndOutputs: true, req.HttpContext.RequestAborted);
        if (run is null || run.Name != nameof(WeatherFlow)) return new NotFoundResult();
        return new OkObjectResult(new
        {
            run.InstanceId, status = run.RuntimeStatus.ToString(), question = run.ReadInputAs<string>(),
            progress = run.SerializedCustomStatus is null ? null : run.ReadCustomStatusAs<Progress>(),
            answer = run.RuntimeStatus == OrchestrationRuntimeStatus.Completed ? run.ReadOutputAs<string>() : null,
            error = run.FailureDetails?.ErrorMessage
        });
    }

    /// <summary>予報を伝える相手を、返事待ちの天気チャットに通知します。</summary>
    /// <param name="req">予報を伝える相手を本文に含むリクエスト。</param>
    /// <param name="id">返事を届ける天気チャットの実行 ID。</param>
    /// <param name="client">実行状態の照会と外部イベントの送信に使う Durable Task クライアント。</param>
    /// <returns>受付時は 202、入力不備なら 400、対象がなければ 404、返事待ちでなければ 409。</returns>
    [Function("ReplyWeather")]
    public async Task<IActionResult> Reply(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "runs/{id}/audience")] HttpRequest req, string id,
        [DurableClient] DurableTaskClient client)
    {
        var message = await MessageAsync(req);
        if (string.IsNullOrWhiteSpace(message)) return new BadRequestObjectResult("相手は1～500文字で入力してください。");
        var run = await client.GetInstanceAsync(id, getInputsAndOutputs: true, req.HttpContext.RequestAborted);
        if (run is null || run.Name != nameof(WeatherFlow)) return new NotFoundResult();
        if (run.RuntimeStatus != OrchestrationRuntimeStatus.Running || run.SerializedCustomStatus is null ||
            run.ReadCustomStatusAs<Progress>()?.Phase != "WaitingForAudience")
            return new ConflictObjectResult("この実行は返事待ちではありません。");
        // 新しい実行を作らず、WeatherFlow が待っている外部イベントとして返事を届ける。
        await client.RaiseEventAsync(id, WeatherFlow.AudienceEvent, message);
        return new AcceptedResult();
    }
}
