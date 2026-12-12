# Microsoft Agent Framework の Durable Extension 調査

**調査日:** 2026-12-12  
**対象:** .NET 実装を中心とした Microsoft Agent Framework Durable Extension

## 結論

Microsoft Agent Framework に Durable Task を組み合わせるための .NET 構成は、次のように整理できる。

```text
Microsoft Agent Framework
  ├─ Microsoft.Agents.AI
  └─ Microsoft.Agents.AI.Workflows
          │
          ├───────────────────────┐
          ▼                       ▼
Microsoft.Agents.AI.DurableTask
  ├─ Durable Agent Entity
  ├─ Durable Workflow 実行
  ├─ 会話状態・履歴・結果配送
  └─ Agent Framework と Durable Task SDK の橋渡し

Durable Task SDK
  ├─ Microsoft.DurableTask.Client
  └─ Microsoft.DurableTask.Worker

Microsoft.Agents.AI.Hosting.AzureFunctions
  ├─ 上記 DurableTask パッケージを利用
  ├─ Azure Functions の登録・Trigger・Binding
  ├─ HTTP / MCP エントリーポイント
  └─ Functions ミドルウェアとメタデータ生成
```

正確な一文は次のとおり。

> Agent Framework と Durable Task SDK を橋渡しし、エージェントとワークフローを永続実行可能にするのが `Microsoft.Agents.AI.DurableTask`。それを Azure Functions（.NET isolated）のホスティングモデルで公開・実行する追加層が `Microsoft.Agents.AI.Hosting.AzureFunctions`。

Functions パッケージは Core の実行エンジンを別の仕組みに「変換」しているわけではない。Functions 固有の登録、Trigger、Binding、HTTP/MCP 入口、ミドルウェアを加えるホスティング層として捉えるのが適切である。

## 1. 対象パッケージと責務

| パッケージ／SDK | 主な責務 |
|---|---|
| `Microsoft.Agents.AI` | `AIAgent` など Agent Framework の基本ランタイム |
| `Microsoft.Agents.AI.Workflows` | ワークフロー定義、Executor、グラフ |
| `Microsoft.DurableTask.Client` | Orchestration の開始、状態取得、イベント送信など |
| `Microsoft.DurableTask.Worker` | Orchestration、Activity、Entity の登録と実行 |
| `Microsoft.Agents.AI.DurableTask` | Agent Framework と Durable Task SDK の接続、Durable Agent、Durable Workflow |
| `Microsoft.Agents.AI.Hosting.AzureFunctions` | 上記を Azure Functions .NET isolated でホストする機能 |

`Microsoft.Agents.AI.DurableTask` のプロジェクトは、Agent Framework / Workflows と Durable Task Client / Worker の双方に依存する。Hosting パッケージはその Core に加えて Azure Functions Worker、Durable Task Extension、HTTP、MCP などを参照する。

## 2. 会話状態と処理進行の分離

このフレームワークでは、同じ「永続化」という言葉でも、保存する対象が異なる。

| 概念 | 実装 |
|---|---|
| 一つのエージェントセッション | Durable Entity |
| 会話履歴・セッション継続情報 | Entity の状態 |
| 複数 Activity や Agent 呼び出しの進行 | Durable Orchestration |
| 通常のワークフロー処理ノード | Durable Activity |
| 人間の承認待ち | 外部イベント |
| 子ワークフロー | Sub-orchestration |

同じ Agent 名でも、異なるセッション ID なら別の会話である。Entity への操作はセッション単位で直列化される。

## 3. `RunAsync` の二つの呼び出し経路

### 3.1 Orchestrator 内から呼ぶ経路

```csharp
DurableAIAgent writer = context.GetAgent("WriterAgent");
AgentSession session = await writer.CreateSessionAsync();

AgentResponse first = await writer.RunAsync("文章を作成して", session);
AgentResponse second = await writer.RunAsync("短く改善して", session);
```

この経路では、`TaskOrchestrationContext.Entities.CallEntityAsync` を通じて Agent Entity を呼ぶ。完了済みの呼び出し結果は Orchestration の履歴に記録される。

ワーカーが停止すると、再起動後に Orchestrator 関数は先頭から再生される。ただし、履歴に記録済みの呼び出しは実行されず、保存済み結果が返される。その後、履歴に存在しない未完了地点から処理が続く。

これは「メモリ上の命令位置へ復帰する」のではなく、**決定論的に再生して未完了地点へ追いつく**仕組みである。

### 3.2 Orchestration の外から Durable Proxy を呼ぶ経路

```csharp
AIAgent agent = services.GetDurableAgentProxy("WriterAgent");
AgentSession session = await agent.CreateSessionAsync();
AgentResponse result = await agent.RunAsync("要約して", session);
```

この経路では Orchestrator の実行履歴がないため、Entity への依頼を非同期で送り、呼び出し元が Entity 状態をポーリングして結果を受け取る。

```text
アプリ
  ├─ Entity に Run を送信
  ├─ Agent Entity が実行
  ├─ 確定結果を Entity 状態へ保存
  └─ アプリが状態をポーリングして結果を取得
```

利用者が手動で結果取得や 60 秒の期限を管理する必要はない。`RunAsync` の内部で自動的に取得される。期限が問題になる主なケースは、ワーカー停止・呼び出し元停止・通信障害などで、完了後の結果取得が長時間遅れた場合である。

## 4. 60 秒の結果保持期間

ここでいう 60 秒は、**Entity の永続状態にある返却用結果メールボックスの保持期間**である。

### 保存される主な情報

| 状態 | 内容 | 60 秒後 |
|---|---|---|
| `terminalResults` | 呼び出し元へ返す応答やエラーの本体 | 取得不可。後で物理削除 |
| `completionReceipts` | その相関 ID が成功／失敗した事実 | Entity が存在する限り残る |
| `conversationHistory` | モデルに渡す会話履歴 | この期限だけでは削除されない |
| `session` | Agent Session やプロバイダーの継続情報 | この期限だけでは削除されない |

期限は次のように計算される。

```text
resultExpiresAt = completedAt + ResultRetentionPeriod
```

既定値は 60 秒である。

```csharp
options.ResultRetentionPeriod = TimeSpan.FromSeconds(60);
```

`null` を指定すると期限なしになる。0 以下は設定エラーである。

### この期限が必要な理由

この返却用コピーの用途は次の二つである。

1. Orchestration を使わない呼び出しで、実行した Entity から呼び出し元へ結果を渡す。
2. 同じ相関 ID が重複配送された場合、モデルを再実行せず、保存済み結果を返す。

Orchestration の再生には、Orchestration 自身の履歴が使われる。したがって、60 秒の結果保持は Orchestration 再生のために追加されているものではない。

### 期限と物理削除の違い

`resultExpiresAt` を過ぎると、物理データがストレージ上に残っていても、結果は論理的に取得不可になる。物理削除は遅延 Entity 操作や後続の成功した実行で行われるため、期限後もすぐにはデータが消えない場合がある。

期限切れ後に同じ相関 ID が届いた場合、次のようになる。

```text
期限内:   保存済み結果を返す
期限後:   「完了済みだが結果は取得不可」とする
```

モデルは再実行されない。これは、新しい相関 ID で再度実行するのとは別である。

### 外部副作用との関係

Entity の状態コミットに含まれるのは Entity ローカルの状態である。メール送信、チケット作成、決済、外部 DB 更新などは含まれない。

```text
外部ツール成功
  ↓
Entity 状態コミット前に障害
  ↓
呼び出しが再実行される可能性
```

したがって、外部副作用を伴うツールや Activity には冪等性が必要である。

## 5. Orchestration の再生とスケールアウト

例えば次の処理を考える。

```csharp
var a = await context.CallActivityAsync<string>("ActivityA");
var b = await context.CallActivityAsync<string>("ActivityB", a);
var c = await context.CallActivityAsync<string>("ActivityC", b);
```

Activity A の完了が履歴へ保存された後、ワーカー A が停止した場合、ワーカー B が同じインスタンスを再生する。

```text
ワーカーA:
  ActivityA 完了
  ActivityA の結果が履歴に保存
  B 呼び出し前に停止

ワーカーB:
  同じ instanceId を再生
  A の結果を履歴から再利用
  B を実行
  C を実行
```

複数ワーカーが同じ Task Hub に接続しても問題ではない。作業はバックエンドが分散する。同じ Orchestration の全処理が常に一つのプロセスへ固定されるわけではない。

ただし、各プロセスが起動時に新しい `ScheduleNewOrchestrationInstanceAsync` を呼べば、それぞれが新規インスタンスを作る。これは分散実行の二重実行ではなく、開始要求を複数回送った結果である。

## 6. Durable Workflow の内部構造

Agent Framework のグラフベース Workflow は、`DurableWorkflowRunner` によって Durable Task へ対応付けられる。

実行は message-driven superstep で進む。

```text
実行可能な Executor の入力を集める
  ↓
並列に dispatch する
  ↓
結果・状態更新・イベントを取り込む
  ↓
後続の Executor のキューへ配送する
  ↓
未処理がなくなるまで繰り返す
```

各ノードの実行先は次のとおり。

| ノード | 実行方法 |
|---|---|
| 通常 Executor | Durable Activity |
| AI Agent | Durable Entity |
| 子ワークフロー | Sub-orchestration |
| RequestPort | 外部イベント待機 |

現在の Durable Workflow の Agent Executor は、Agent 実行ごとに新しいセッションを作る実装である。手書き Orchestration で一つの `AgentSession` を複数回渡して会話を継続する例と区別する必要がある。

また、Agent／モデルの出力はワークフロー制御命令として再解釈されない。状態更新、イベント、停止要求などを実行できるのは、信頼された Activity／子ワークフローの出力境界である。

## 7. ストリーミングについて

通常の Durable Agent Proxy の `RunStreamingAsync` は、DTS 経由のライブトークンストリームではない。Orchestrator 用の実装も、最終応答を更新列へ変換するもので、モデルのトークンをリアルタイム中継する仕組みではない。

ライブ配信が必要な場合は、`IAgentResponseHandler` などを使い、Redis Streams のような別の耐障害配信経路へ書き出す方式を検討する。これは Entity の状態保存と別の責務である。

## 8. Durable Task SDK と Durable Extension は独立

Durable Task SDK 自体は、Microsoft Agent Framework を必要としない。

公式の SDK 概要では .NET Durable Task SDK が GA と記載されている。Agent のない通常の Orchestrator／Activity、再生、外部イベント、タイマー、スケールアウトはすべて Durable Task SDK の機能である。

基本的な Standalone 構成は次のとおり。

```text
Microsoft.DurableTask.Worker.AzureManaged
Microsoft.DurableTask.Client.AzureManaged

ワーカー／クライアント
    │
    └─ Durable Task Scheduler
```

Console App、Worker Service、ASP.NET Core などで利用できる。

## 9. Azure 内と Azure 外の実行

| 構成 | ワーカーの場所 | 状態バックエンド | 評価 |
|---|---|---|---|
| Azure 内の汎用ホスティング | VM、AKS、Container Apps など | Azure DTS | 標準的な利用構成 |
| Azure Functions | Functions | DTS、または Durable Functions の別ストレージプロバイダー | Azure Functions モデル |
| Azure 外のワーカー | オンプレミス、他クラウドなど | Azure DTS | 技術的には可能。ただし Azure 接続と Entra ID 認証が必要 |
| ローカル DTS エミュレーター | 開発 PC | エミュレーター | 開発・テスト用。本番用ではない |
| 完全な Azure 非依存 | オフライン環境など | Azure 以外 | 新 SDK の標準公式構成には該当しない |

Azure 外でワーカーを実行しても、DTS を Azure 上で使う場合、Azure への依存は残る。Managed Identity を使えないため、Service Principal＋証明書／シークレットや Workload Identity Federation などを用意し、RBAC とネットワーク接続を管理する必要がある。

そのため、ワーカーと DTS の双方を Azure 上へ置くのが最も運用しやすい。

## 10. Standalone SDK とバックエンド

このリポジトリの Console サンプルは、`UseDurableTaskScheduler` による DTS 接続を使用する。

調査上の正確な整理は次のとおり。

- 新しい Standalone Durable Task SDK の公式標準構成は DTS。
- Azure Storage の接続文字列を `UseDurableTaskScheduler` に差し替えるだけでは、Storage へ直接接続できない。
- 新 SDK には汎用 gRPC 接続面もあるため、「DTS 以外への技術的接続が絶対に不可能」と断定するのは強すぎる。
- ただし、DTS 以外の gRPC 側とこの Agent Framework 拡張の互換性は、本リポジトリでは文書化・検証されていない。
- Azure Functions の Durable Functions は Azure Storage を公式にサポートする。ただし、この Agent Framework 拡張リポジトリの Functions サンプル／統合テストは DTS 前提であり、Storage での全機能実証とは別である。
- DTS の work-item filtering に依存する新旧 Entity の side-by-side 移行は、Storage へそのまま持ち込めない。Storage 系では文書化された代替として offline cutover がある。
- 旧 `azure/durabletask` の Durable Task Framework は、新しい `microsoft/durabletask-dotnet` SDK とは別物である。旧 Framework の Storage／MSSQL 対応を、新 SDK の Agent Framework 拡張へそのまま読み替えてはならない。

## 11. GA と Microsoft Ignite 2026 の時系列

Microsoft Agent Framework の Durable Task Extension は、Microsoft Ignite 2026 より前に GA と発表された。

| 日付 | 出来事 |
|---|---|
| 2026-11-09 | 公式 GA 記事「Durable Task extension for Microsoft Agent Framework is now Generally Available」 |
| 2026-11-17〜20 | Microsoft Ignite 2026 |
| 2026-11-17 | Ignite の更新記事で、Durable Extension を GA 項目として紹介 |
| 2026-12-01 | GA 設計判断を解説する Agent Framework チームの記事を公開 |

したがって、正確な表現は次のとおり。

> Durable Task Extension for Microsoft Agent Framework は Ignite 2026 の時点で GA だったが、専用の GA 発表は Ignite 開始前の 2026 年 11 月 9 日に行われた。Ignite 記事では、その GA を一連の Azure Functions／Durable Task 更新として改めて紹介した。

NuGet API は調査環境のプロキシで確認できなかったため、NuGet パッケージの厳密な公開時刻まではこの調査記録に含めていない。

## 12. 実利用時の設計判断

このフレームワークが特に適するのは、次のような処理である。

- 複数ステップの LLM／Agent 処理
- 数時間〜数日待つ人間承認
- 複数 Agent の並列実行と集約
- プロセス再起動後も続けたい処理
- 同じ Task Hub で複数ワーカーをスケールアウトする業務
- 会話状態を Durable Entity に保持したい Agent
- Azure Functions の既存運用基盤に載せたい Agentic Workflow

一方、次のような要件は別途設計が必要である。

- ツールや Activity の副作用を exactly-once にしたい
- 完全なオフライン環境で新 SDK を実行したい
- LLM のトークンをリアルタイム配信したい
- 60 秒を超えて返却用結果だけを保持したい
- 大きな成果物を永続保存したい

成果物を後から長期間参照する場合、結果メールボックスの保持期間を延ばすだけでなく、業務用 DB や Blob Storage へ保存する設計を検討する。

## 13. 参照情報

### Microsoft Learn

- [Durable Task SDKs overview](https://learn.microsoft.com/en-us/azure/durable-task/sdks/durable-task-overview)
- [Durable Task storage providers](https://learn.microsoft.com/en-us/azure/durable-task/common/durable-task-storage-providers)
- [Durable Task Scheduler](https://learn.microsoft.com/en-us/azure/durable-task/scheduler/durable-task-scheduler)
- [Portable Durable Task SDK quickstart](https://learn.microsoft.com/en-us/azure/durable-task/sdks/quickstart-portable-durable-task-sdks?pivots=csharp)
- [Durable Extension for Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/hosting/durable-extension)
- [Azure Functions hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/azure-functions)

### Microsoft 公式ブログ

- [Durable Task extension for Microsoft Agent Framework is now Generally Available](https://techcommunity.microsoft.com/blog/appsonazureblog/durable-task-extension-for-microsoft-agent-framework-is-now-generally-available/4571100)
- [What's new in Azure Functions and Durable Task Scheduler at Microsoft Ignite 2026](https://techcommunity.microsoft.com/blog/AppsonAzureBlog/whats-new-in-azure-functions-and-durable-task-scheduler-at-microsoft-ignite-2026/4573933)
- [Engineering Durable AI Agents for Production: Design Decisions Behind the GA Release](https://devblogs.microsoft.com/agent-framework/engineering-durable-ai-agents-for-production-design-decisions-behind-ga/)

### GitHub

- [microsoft/agent-framework-durable-extension](https://github.com/microsoft/agent-framework-durable-extension)
- [microsoft/durabletask-dotnet](https://github.com/microsoft/durabletask-dotnet)
- [Microsoft Durable Task docs and samples](https://github.com/Azure-Samples/Durable-Task-Scheduler)

