#:package Aspire.Hosting.AppHost@17.0.1
#:package Aspire.Hosting.Dotnet@17.0.1
#:package Aspire.Hosting.Azure.Functions@17.0.1
#:property TargetFramework=net11.0

#pragma warning disable ASPIREDURABLETASK001, ASPIREDOTNETPROJECT001

var builder = DistributedApplication.CreateBuilder(args);
// Azurite は Functions ホスト用、スケジューラーは実行履歴用。ワーカーだけを止めても履歴は残る。
var storage = builder.AddAzureStorage("storage").RunAsEmulator();
var scheduler = builder.AddDurableTaskScheduler("scheduler").RunAsEmulator();
var hub = scheduler.AddTaskHub("weatherhub").WithTaskHubName("default");
var worker = builder.AddAzureFunctionsProject("weather-worker", "../WeatherWorker/WeatherWorker.csproj")
    .WithHostStorage(storage)
    .WithReference(hub)
    .WaitFor(scheduler);
builder.AddDotnetProject("weather-web", "../Web/WeatherChat.Web.csproj")
    .WithEnvironment("WeatherApi", worker.GetEndpoint("http"));

builder.Build().Run();
