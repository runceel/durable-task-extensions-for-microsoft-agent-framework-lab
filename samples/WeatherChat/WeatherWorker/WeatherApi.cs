using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Client;

namespace WeatherWorker;

public sealed class WeatherApi(ModelSettings model)
{
    // The local UI sends plain text; the two POST routes never accept a model endpoint from clients.
    private static async Task<string?> MessageAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        var chars = new char[501];
        var length = await reader.ReadBlockAsync(chars.AsMemory(), request.HttpContext.RequestAborted);
        return length is > 0 and <= 500 ? new string(chars, 0, length).Trim() : null;
    }

    [Function("StartWeather")]
    public async Task<IActionResult> Start(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "runs")] HttpRequest req,
        [DurableClient] DurableTaskClient client)
    {
        if (!model.IsConfigured)
            return new ObjectResult("Azure OpenAI の接続先とデプロイ名を設定してください。") { StatusCode = 503 };
        var message = await MessageAsync(req);
        if (string.IsNullOrWhiteSpace(message)) return new BadRequestObjectResult("質問は1～500文字で入力してください。");
        var id = await client.ScheduleNewOrchestrationInstanceAsync(nameof(WeatherFlow), message);
        return new AcceptedResult($"/api/runs/{id}", new { id });
    }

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
        await client.RaiseEventAsync(id, WeatherFlow.AudienceEvent, message);
        return new AcceptedResult();
    }
}
