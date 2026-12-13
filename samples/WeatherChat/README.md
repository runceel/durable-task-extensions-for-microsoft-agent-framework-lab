# 天気チャット（.NET 11）

天気 Agent が予報を調べ、人が「誰向けに伝えるか」を決めたら猫型 Agent が答えます。人の返事を待つ間に Functions を再起動しても、同じ実行 ID から続きを実行できることを見るデモです。

## 起動

.NET 11 SDK、Azure Functions Core Tools v4（.NET 11 対応版）、Aspire CLI 17、起動済みのコンテナーランタイム、Azure CLI が必要です。Azure 側では、ツール呼び出しに対応した既存の Azure OpenAI デプロイと、サインインするユーザーにモデルの推論権限が必要です。モデルへのリクエストには利用料がかかります。

`samples\WeatherChat` で、初回のみ以下を実行します。

```powershell
az login
if (-not (Test-Path .\WeatherWorker\local.settings.json)) {
    Copy-Item .\WeatherWorker\local.settings.example.json .\WeatherWorker\local.settings.json
}
```

`local.settings.json` がすでにある場合は上書きせず、そのファイルを使ってください。`Values` の `AZURE_OPENAI_ENDPOINT` にリソースのエンドポイント（例：`https://<resource>.openai.azure.com/`）、`AZURE_OPENAI_DEPLOYMENT` に**デプロイ名**を指定します。キーは使いません。このファイルは Git の対象外です。

```powershell
aspire run --apphost .\Host\apphost.cs
```

Aspire Dashboard で `weather-web` の URL を開きます。`weather-worker`（Functions）、`scheduler`（DTS エミュレーター）、`storage`（Azurite）はそれぞれ別のリソースです。初回はイメージ取得に時間がかかるので、本番前に一度起動しておくと安心です。

## 実演

1. 「品川の天気を教えて」を送ります。天気ツールの予報はデモ用の固定値で、品川は晴れ、それ以外は雨です。
2. **「この予報、誰向けに伝える？」が出たら**、実行 ID を確認します。この時点で天気 Agent の結果は履歴に記録されています。
3. Aspire Dashboard で **`weather-worker` だけ**を停止し、Blazor の画面が接続待ちになるのを見てから起動します。`scheduler` や AppHost 全体は停止しません。
4. 同じ画面で「洗濯する人向け」と返します。同じ実行 ID で猫型 Agent が天気と用途に合わせて回答します。ブラウザーを更新しても、同じ URL から実行に戻れます。
5. Aspire Dashboard で `scheduler` の **Manage** を開き、**Local Emulator → default → 同じ実行 ID** を選びます。**Timeline** には `weatheragent`、`Audience`、`catagent` の3件が並びます。**History** では天気 Agent の結果が再起動前に記録され、再起動後に同じ Agent をもう一度呼んでいないことが分かります。

終了時は `aspire run` のターミナルで `Ctrl+C`。ここで扱うのは**ワーカー再起動**からの復旧です。DTS エミュレーターを破棄した後の履歴保持を示すものではありません。

## Agent とツールのトレース

Aspire Dashboard の **Traces** で `execute_tool GetForecast` を検索し、該当のトレースを開きます。`invoke_agent WeatherAgent(…)` を展開すると、モデルに問い合わせる `chat` → `execute_tool GetForecast` → ツールの結果を受けて回答を作る `chat` が、同じ Agent の子スパンとして時系列に並びます。

ローカルの Aspire デモでは、`chat` の属性でプロンプトと応答本文、`execute_tool GetForecast` の属性でツールの引数と結果も確認できます。本文の記録は `OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT=true` かつ OTLP トレースの送信先がループバックの場合だけ有効です。入力した内容がそのまま残るので、実演には機密情報を使わないでください。

この DTS エミュレーター構成で確認した実行では、`orchestration:WeatherFlow`、天気 Agent、猫型 Agent のトレース ID はそれぞれ別でした。**実行全体と人の返事は DTS の Timeline、各 Agent の内部は Aspire の Traces** で確認します。

## コードの入口

- [WeatherFlow.cs](WeatherWorker/WeatherFlow.cs)：天気 Agent → `WaitForExternalEvent` → 猫型 Agent。オーケストレーターからモデル API を直接呼ばず、Durable Agent 経由で呼びます。
- [Program.cs](WeatherWorker/Program.cs)：Azure OpenAI、2つの Agent、固定予報ツールの登録。
- [WeatherApi.cs](WeatherWorker/WeatherApi.cs)：実行の開始、状態取得、同じ ID への返事。ローカル実演用で、インターネットへの公開は想定していません。
- [Home.razor](Web/Components/Pages/Home.razor)：実行 ID を URL に保持する Blazor の画面。
- [apphost.cs](Host/apphost.cs)：Web、Functions、DTS、Azurite の起動と接続。
