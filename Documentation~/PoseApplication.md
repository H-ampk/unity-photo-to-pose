# 計算済み回転の適用とリセット

`PoseApplier` は `PoseSolution` のローカル回転だけを、シーン内 Humanoid の対象ボーンへ書き込む。回転の再計算はしない。`PoseRest` は #12 の計算基準であり、Reset 用の復元状態ではない。

## 役割の分離

|状態|取得タイミング|用途|
|---|---|---|
|`PoseRest`|計算の直前。呼び出し側が保持する|方向とローカル回転の計算基準。適用後の姿勢を次の計算基準にしない|
|Reset 基準|そのアバターへ初めてボーンを書いた直前|Reset で戻すローカル回転。現在の改変済み姿勢を保存し、T ポーズへは戻さない|

2回目以降の Apply は、すでに保存したボーンの Reset 基準を上書きしない。まだ書いていないボーンは、初めて書く直前の回転と、そのボーンの Prefab Override を同じタイミングで追加する。アバターごとに独立し、別アバターの保存状態は共有しない。Reset が成功したあとの次の Apply では、その時点の姿勢を新しい基準にする。

ボーンごとの Override 記録は、`m_LocalRotation` と `m_LocalEulerAnglesHint` の各プロパティについて、有無、値、参照を保持する。状態は未取得、取得済みで Override なし、取得済みで Override あり、取得済みだが参照解決に失敗、を区別する。Override が無かった状態も空の記録として残し、参照解決の失敗は参照切れの状態として保持する。再 Apply では記録済みボーンの Override 基準を上書きしない。参照切れがあるアバターでは Apply と Reset を中止し、Baseline も既存 Override も変更しない。対象外アバターの Apply と Reset は継続できる。Reset は各ボーンを、そのボーンへ初めて書いた直前の回転と Override へ戻し、対象外プロパティと後から付いた無関係な Override は現在の状態を残す。一括 Revert は使わない。Prefab 原本には書かない。参照を解決できない記録がある場合は、書き込み前に Reset を失敗させる。

Prefab インスタンスへ後から追加した GameObject、およびその配下の Transform は、対応する Prefab 原本が無い。これらが Humanoid の適用対象ボーンでも、回転 Baseline は通常どおり保存し、Override は正常な空記録として保持する。Apply と Reset は続行し、Reset は初回書き込み直前の回転へ戻す。追加 GameObject 自体は削除せず、その Override も壊さない。対応する原本がある通常の Prefab ボーンで参照を解決できない場合は、追加ボーンとは区別して Unresolved として保護し、安全に復元できなければ書き込み前に中止する。`AddSources` の結果が空という理由だけでは、すべてを正常扱いしない。判定には `PrefabUtility.GetCorrespondingObjectFromSource`、`GetCorrespondingObjectFromOriginalSource`、`IsAddedGameObjectOverride`、`GetPrefabInstanceStatus` を使う。Prefab に属さない通常の Transform は、従来どおり Prefab Override なしとして扱う。

初回 Apply のあとでも、記録済みの通常 Prefab ボーンについて原本参照を再確認する。Override 記録が空でも、この確認は省略しない。原本が一時的に失われ、Animator とシーン上のボーンが残っている場合は、再 Apply と Reset を書き込み前に中止する。このとき新しい Baseline は取得せず、Transform、Prefab Override、最終適用回転、既存の Undo 履歴も変えない。参照が戻れば、既存の再解決処理のあとで再 Apply と Reset を続行する。

## Baseline の状態

アバターごとの Baseline は、次の状態を区別する。Conflict は Active な記録に対する操作時の判定として扱う。

|状態|意味|
|---|---|
|Empty|初回 Apply 前。復元記録はない|
|Active|有効な Baseline があり、ボーンと Override の参照をすべて解決できる|
|Unresolved|復元記録はあるが、ボーン、Override、または通常 Prefab ボーンの原本参照を解決できない|
|Legacy|旧形式の記録があり、最終適用回転が不明|
|Conflict|ツールの最終適用後に、対象ボーンの手動編集がある|

Empty では Apply が新しい Baseline を取得できる。Reset は何もしない。Active では再 Apply が初回 Baseline を再利用し、Reset が初回適用直前へ戻す。Unresolved では Apply、再 Apply、Reset、`PoseRest` の再取得を行わない。現在姿勢から新しい Baseline や `PoseRest` を作らない。Legacy でも Apply、再 Apply、Reset、`PoseRest` の再取得を行わない。初期回転や現在回転を最終適用回転として代用しない。Conflict では再 Apply と Reset を中止し、手動編集を残す。Legacy は Conflict とは別の状態として扱う。

初回 Apply は Empty から Active へ進む。再 Apply は Active のまま、未記録ボーンだけを追加する。Reset が成功すると Empty に戻る。Apply / Reset の Undo は直前の状態へ戻し、Redo は操作後の状態へ進む。手動編集は Active を Conflict 判定にする。ボーン参照切れ、Override 参照切れ、通常 Prefab ボーンの原本参照切れ、またはそれらの組み合わせは Unresolved にする。参照がすべて戻れば Active に戻り、そのあとで Conflict 判定を行う。一部だけ戻った場合は Unresolved のままにする。例外時は操作前の Baseline、姿勢、Override へ戻す。

## 参照切れと復旧

ボーン参照を1本でも解決できない場合も、アバターの識別情報、未解決ボーンの参照 ID、解決できたボーンの回転、元の Override 記録を保持する。`SyncPayload` や SessionState の再読み込みで未解決記録を空の Baseline や Empty にしない。同名オブジェクトへの付け替えや、別アバターへの再接続はしない。解決には保存済みの `GlobalObjectId` を使い、対象アバターに属する参照だけを受け入れる。

Apply と Reset の事前確認では、未解決のボーン参照と Override 参照の再解決を試みる。あわせて、記録済みの通常 Prefab ボーンに対応する原本があるかを確認する。空の Override 記録でも、この原本確認は省略しない。ドメインリロードや Undo / Redo を復旧条件にしない。全参照が戻った場合だけ処理を続け、1件でも残っていれば書き込み前に中止する。部分的な復元はしない。参照復旧後も手動編集の競合チェックを行う。対象外アバターの Apply と Reset は継続できる。

参照切れの明示的な破棄操作は、今回の UI には置かない。記録を捨てる場合は、別途の破棄手段が必要になる。

## アバターの識別

Baseline はアバターごとに、生存中の Animator 参照、`GlobalObjectId`、InstanceID、所属ボーンの識別情報で追跡する。未保存シーンの初回保存や、別シーンへの移動で生存中の同一アバターの `GlobalObjectId` が変わっても、同じオブジェクトだと確認できた場合は識別情報を更新し、既存 Baseline を Empty として扱わない。ボーンと Prefab ルートの `GlobalObjectId` 変化も同じタイミングで更新する。

InstanceID の一致だけでは同一と断定しない。破棄済みオブジェクトの InstanceID 再利用、同名アバター、複製した別アバター、同一 Prefab の別インスタンスへ Baseline を引き継がない。同一性を保証できない場合は Apply、再 Apply、Reset、`PoseRest` の再取得を中止し、既存 Baseline を上書きしない。実際のシーン保存やシーン移動そのものは、この文書の自動検証対象に含めない。

## 旧形式 SessionState

以前の SessionState は、アバター全体の `PropertyModification` 一覧を保持することがある。現行形式はボーン単位の記録である。読み込み時は形式を区別し、未解決のあいだも旧形式であることを残す。参照が戻ったあとも、復元対象は対象ボーンの `m_LocalRotation` と `m_LocalEulerAnglesHint` に限る。ルート Transform、`localPosition`、`localScale`、BlendShape、Renderer、GameObject の有効状態、対象外ボーン、その他ユーザーが追加した Override は戻さない。旧形式の読み込みと再シリアライズを繰り返しても、この絞り込み条件を失わない。復元可能性を保証できない場合は処理を中止し、旧形式の記録を無条件には破棄しない。

この変更より前の SessionState には、最終適用回転の `applied` 配列が無い。`applied` が無い、空、またはボーン数より短い記録は、最終適用回転が不明な旧形式として扱う。初期回転を最終適用回転として使わず、現在の回転からも推測しない。この状態では Apply、再 Apply、Reset を中止し、新しい Baseline も取得しない。既存の Baseline と Override は残し、適用済み姿勢から `PoseRest` を再取得しない。再シリアライズと Undo / Redo のあとも旧形式の保護状態を維持する。対象外アバターの操作は継続できる。表示は `This pose was applied using an older version. The original applied rotation data is unavailable. Apply and Reset have been blocked to protect your existing edits. No changes were made.` とする。旧形式の完全な移行は行わない。明示的な Baseline 破棄操作も置かない。

ポーズ適用中のパッケージ更新は避ける。パッケージを更新する前に Reset する。SessionState は Editor 終了後には維持されない。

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

SessionState から戻したボーン、Override の `target`、必要な `objectReference`、または記録済みの通常 Prefab ボーンの原本を解決できない場合は、専用の失敗として扱う。表示は `Unable to restore the original prefab overrides. The saved reference could not be resolved. No changes were made.` とする。この失敗では Transform、Prefab Override、Baseline を変更しない。参照切れの状態は `SyncPayload`、SessionState の再読み込み、無関係な Undo / Redo のあとも残す。Apply と Reset の直前にも保存済み参照の再解決を試み、すべて戻った場合だけ続行する。

旧形式で最終適用回転が不明な場合も、専用の失敗として扱う。手動編集の競合や参照切れとは別の表示にする。この失敗でも Transform、Prefab Override、Baseline を変更しない。

## ドメインリロード

適用済みのボーン回転はシーン上に残る。ウィンドウを閉じても姿勢は維持する。Reset 基準は `SessionState` に `GlobalObjectId` で残し、同じ Editor セッションのドメインリロード後も Reset できるようにする。環境確認中や推定中の実行フラグ、進捗、`CancellationTokenSource` はリロード後に持ち越さない。再有効化したウィンドウでは Estimate / Apply / Reset / Check を再び操作できる。Unity がドメインリロードで Undo 履歴を消すため、リロード前の Apply / Reset を Undo で戻すことはできない。Editor を終了すると SessionState も消える。ボーンや Override の参照が一時的に切れても、保存済みの識別情報と復元記録は SessionState に残す。アバター自体を解決できない記録も、同じ Editor セッションのあいだは捨てない。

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

ドメインリロード後も、同じ Editor セッションなら Baseline は `SessionState` から戻る。ウィンドウが保持する `PoseRest` キャッシュは永続化しない。リロード後の再 Apply は Baseline から `PoseRest` を再構成する。ボーン参照、Override 参照、または通常 Prefab ボーンの原本参照を解決できない場合は Baseline を残し、Unresolved として Apply と Reset を止める。現行姿勢を新しい基準としては使わない。参照が戻れば元の Baseline を使い、そのあとで手動編集の競合を確認する。生存中アバターの `GlobalObjectId` が変わった場合は、同一オブジェクトだと確認できたときだけ識別情報を更新する。旧形式のアバター全体記録は、参照復旧後も対象ボーンの回転 Override だけへ絞り込む。最終適用回転が無い旧形式では、Apply と Reset を止め、既存の Baseline を維持する。Prefab インスタンスへ追加したボーンは、原本 Override が無い正常な記録として SessionState にも残す。ポーズ適用中のパッケージ更新は避け、更新前に Reset する。Editor 終了後の Baseline 永続化は行わない。SessionState は Editor を終了すると消える。
