# Durable Task Extension for Microsoft Agent Framework が GA に!!

[エバが選ぶ！Microsoft Ignite 2026 デモ祭り](https://msdevjp.connpass.com/event/415062/)（2026年12月14日）向けの **10分LTのシナリオ案**。スライドやデモの実装ではなく、現時点での進行メモ。

**伝えたいこと：** Azure で Agent を動かすとき、Microsoft Foundry Agent Service に加えて、長時間続く業務なら Durable Functions も検討したい。特に好きなのは、人の返事を待つ間にワーカーが再起動しても仕事が続き、その経過を Durable Task Scheduler（DTS）のダッシュボードで確かめられるところ。

| 時間 | 進行 |
|---|---|
| 0:00–1:15 | タイトル、Ignite との関係、自分がこの技術を選んだ理由 |
| 1:15–5:45 | ライブデモ前半：Blazor から開始 → 人の返事待ち → Functions を再起動 → 猫が回答 |
| 5:45–8:15 | ライブデモ後半：DTS ダッシュボードで同じ実行の履歴をたどる |
| 8:15–9:00 | Functions 以外の実行方法にも触れて締める |
| 9:00–10:00 | モデル応答、再起動、配信画面の切り替えのための予備 |

## 導入：なぜこれを選んだか（1分15秒）

- Durable Task Extension for Microsoft Agent Framework は、Ignite 直前の **11月9日に GA が告知され、11月17日の Ignite 記事でも紹介された**。
- 長年使われてきた Durable Functions で、これまでの Activity と同じワークフローに Agent の呼び出しや人の判断を組み込める。長時間実行、リトライ方針、Agent の会話履歴管理を一つずつ説明するより、今回は「途中で止めても続く」を見せる。
- デモへの一言：「天気を聞くだけなら普通のチャットで十分です。今日はその途中で、Functions のプロセスを落としてみます。」

## ライブデモ：誰向けの天気予報？（7分）

### 操作を見せる（4分30秒）

| 操作 | 見てほしいこと |
|---|---|
| Ignite テーマに雰囲気を合わせた Blazor のチャット画面で「品川の天気を教えて」と送る。 | 新しい Orchestration が一つ始まる。後で照合できるよう `instanceId` を見せる。 |
| Orchestrator が天気 Agent を呼ぶ。Agent のツールはデモ用の固定予報（品川は晴れ、それ以外は雨）を返す。 | 「品川は晴れ」が得られたあと、画面に「この予報、誰向けに伝える？」と表示。ここで Orchestrator は外部イベント待ちに入る。 |
| まだ返事をせず、**Aspire Dashboard** で Functions のプロセスだけを停止し、再起動する。 | Blazor と DTS エミュレーターは動かしたまま。止めるのはモデルの生成中ではなく、天気の取得が履歴に記録された後。 |
| Blazor に戻り「洗濯する人向け」と返す。 | 新規実行ではなく、**先ほどの `instanceId`** に人の返事を届ける。そこから後半の Agent 処理へ進む。 |
| 最後に猫型 Agent が予報をまとめる。 | 回答例：「品川は晴れ。今日は洗濯日和だにゃん」。予報と、人が再起動後に指定した用途の両方が回答に反映される。 |

### 履歴で種明かしする（2分30秒）

**DTS ダッシュボード**で、Blazor に表示した `instanceId` の履歴を開く。天気 Agent の呼び出し結果、人の返事のイベント、最後の Agent の呼び出し結果を順に指す。Aspire で見せたのは**プロセスの停止・起動**、ここで見せるのは**一つの仕事がどう進んだか**。

説明の要点：「再起動したワーカーは Orchestrator を先頭から再生します。でも天気の結果は記録済みなので、もう一度モデルに品川の天気を聞くわけではありません。人の返事を受けて、その先に進みました。」今回は失敗した Activity の自動リトライではなく、**記録済みの結果を使った再開**のデモ。

## 締め（45秒）

今日は Azure Functions で動かしたが、DTS をバックエンドにして .NET ワーカーで同じように Agent を組み合わせる選択肢もある。「シェルやローカルファイルシステムを必要としない Agent なら、自分が堅牢に動かすための基盤として推したい。ぜひ試してみてください。」

## まだ決めていないこと

天気 Agent と最後の猫型 Agent の間に、追加でツール付き Agent を入れるか、その数と役割は未定。7分のデモ枠で、人の介入・再起動・履歴の見やすさを優先して決める。

参考：[公式 GA 告知（11月9日）](https://techcommunity.microsoft.com/blog/appsonazureblog/durable-task-extension-for-microsoft-agent-framework-is-now-generally-available/4571100) ／ [Ignite の公式まとめ（11月17日）](https://techcommunity.microsoft.com/blog/AppsonAzureBlog/whats-new-in-azure-functions-and-durable-task-scheduler-at-microsoft-ignite-2026/4573933) ／ [リポジトリ内の調査記録](../research/2026-12-12-durable-extension-study.md)
