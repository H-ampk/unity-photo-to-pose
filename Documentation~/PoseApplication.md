# 計算済み回転の適用とリセット

`PoseApplier` は `PoseSolution` のローカル回転だけを、シーン内 Humanoid の対象ボーンへ書き込む。回転の再計算はしない。`PoseRest` は #12 の計算基準であり、Reset 用の復元状態ではない。

## 役割の分離

|状態|取得タイミング|用途|
|---|---|---|
|`PoseRest`|計算の直前。呼び出し側が保持する|方向とローカル回転の計算基準。適用後の姿勢を次の計算基準にしない|
|Reset 基準|そのアバターへ初めてボーンを書いた直前|Reset で戻すローカル回転。現在の改変済み姿勢を保存し、T ポーズへは戻さない|

2回目以降の Apply は、すでに保存したボーンの Reset 基準を上書きしない。まだ書いていないボーンは、初めて書く直前の回転と、そのボーンの Prefab Override を同じタイミングで追加する。アバターごとに独立し、別アバターの保存状態は共有しない。Reset が成功したあとの次の Apply では、その時点の姿勢を新しい基準にする。

ボーンごとの Override 記録は、`m_LocalRotation` と `m_LocalEulerAnglesHint` の各プロパティについて、有無、値、参照を保持する。状態は未取得、取得済みで Override なし、取得済みで Override あり、取得済みだが参照解決に失敗、を区別する。Override が無かった状態も空の記録として残し、参照解決の失敗は参照切れの状態として保持する。再 Apply では記録済みボーンの Override 基準を上書きしない。参照切れがあるアバターでは Apply と Reset を中止し、Baseline も既存 Override も変更しない。対象外アバターの Apply と Reset は継続できる。Reset は各ボーンを、そのボーンへ初めて書いた直前の回転と Override へ戻し、対象外プロパティと後から付いた無関係な Override は現在の状態を残す。一括 Revert は使わない。Prefab 原本には書かない。参照を解決できない記録がある場合は、書き込み前に Reset を失敗させる。

## 適用

1. メインスレッドで `BoneMapper.TryMap` する。永続アセット、Prefab Stage、プレビューシーン、無効な Animator / Avatar / 非 Humanoid は拒否する。
2. `PoseSolution` が同じ Animator と `PoseRest` に結び付いていることを確認する。別アバター向けの計算結果は適用しない。
3. `Solved` の対象だけを親から子の順に検証する。`Skipped` と手ボーンは変更しない。スキップした親を初期姿勢へ戻さない。非有限、ゼロ Quaternion は拒否し、書き込み前に正規化する。
4. 全対象の検証が終わるまで Transform を書かない。途中失敗時は適用開始直前の回転へ戻し、その Undo グループも取り消す。
5. 1回の Apply を1回の Undo にまとめる。適用後に毎フレーム上書きしないので、手動調整できる。

位置、スケール、骨長、Animator ルート、BlendShape、指、表情、Prefab 原本、シーンの自動保存は扱わない。Hips などの回転で子のワールド位置が変わることは正常。`Animator.Rebind()` は使わない。

## Undo と Reset

`Undo.IncrementCurrentGroup`、`Undo.RecordObjects`、`Undo.SetCurrentGroupName`、`Undo.CollapseUndoOperations` を使う。失敗時は `Undo.RevertAllDownToGroup` でその操作だけを戻し、以前の履歴は残す。Reset も Undo / Redo できる。Reset 基準は Undo 対象の Editor 専用オブジェクトに載せ、Undo / Redo と保存状態を揃える。

Apply 前の Reset、Reset の連続実行は何も変更しない。Apply を Undo したあとは、その Apply が無かった状態に戻るので、直後の手動編集を Reset で消さない。

Apply 後に、ツールが書いたボーンの現在回転が最終適用値と 0.05 度を超えて違う場合は競合とする。判定は `Quaternion.Angle` を使わず、正規化した相対 Quaternion と `atan2` を double 精度で計算する。`q` と `-q` は同じ回転として扱う。NaN、Infinity、ゼロ Quaternion など不正な値は競合なしにしない。再 Apply と Reset はその編集を黙って上書きせず、何も変更しない。手や BlendShape など対象外の編集は競合にしない。競合したボーン名を表示し、ユーザーが Undo するか適用値へ戻すまで Reset 用の記録を残す。

SessionState から戻した Override の `target` または必要な `objectReference` を解決できない場合は、専用の失敗として扱う。表示は `Unable to restore the original prefab overrides. The saved reference could not be resolved. No changes were made.` とする。この失敗では Transform、Prefab Override、Baseline を変更しない。参照切れの状態は `SyncPayload`、SessionState の再読み込み、無関係な Undo / Redo のあとも残す。

## ドメインリロード

適用済みのボーン回転はシーン上に残る。ウィンドウを閉じても姿勢は維持する。Reset 基準は `SessionState` に `GlobalObjectId` で残し、同じ Editor セッションのドメインリロード後も Reset できるようにする。環境確認中や推定中の実行フラグ、進捗、`CancellationTokenSource` はリロード後に持ち越さない。再有効化したウィンドウでは Estimate / Apply / Reset / Check を再び操作できる。Unity がドメインリロードで Undo 履歴を消すため、リロード前の Apply / Reset を Undo で戻すことはできない。Editor を終了すると SessionState も消える。アバターやボーンが破棄されていれば古い参照は捨てる。

## 呼び出し例

```csharp
if (!BoneMapper.TryMap(animator, out var map, out _) ||
    !PoseRetargeter.TryCaptureRest(map, out var rest) ||
    !PoseRetargeter.TrySolve(pose, map, rest, out var solution) ||
    !PoseApplier.TryApply(animator, solution))
    return;

// 手動調整のあと
PoseApplier.TryReset(animator);
```

通常 UI では、推論成功だけではアバターを変えず、Apply を押したときに `BoneMapper`、基準姿勢、`PoseRetargeter`、`PoseApplier` を順に呼ぶ。2回目以降の Apply は、適用済みアバターの初回基準を再利用して回転の累積を防ぐ。ウィンドウの `PoseRest` キャッシュが無いときは、Reset 用 Baseline のローカル回転と現在の階層から `PoseRest` をメモリ上で再構成する。この再構成は Transform を書かず、Undo、Prefab Override、Scene Dirty も変えない。未マップの中間ボーン、実親の回転とスケール、初期ボーン軸を含めてワールド姿勢を組み直す。安全に再構成できない場合は Apply を失敗させる。`PoseRest` は計算基準、Baseline は Reset 用の復元状態であり、互いに置き換えない。Reset はアバターごとの初回適用直前の姿勢へ戻し、画像を変えても基準が残っていれば使える。

ドメインリロード後も、同じ Editor セッションなら Baseline は `SessionState` から戻る。ウィンドウが保持する `PoseRest` キャッシュは永続化しない。リロード後の再 Apply は Baseline から `PoseRest` を再構成する。ボーン参照を解決できない場合は Baseline を捨て、現行姿勢を新しい基準としては使わない。Override 参照だけを解決できない場合は Baseline を残し、参照切れとして Apply と Reset を止める。Editor 終了後の Baseline 永続化は行わない。
