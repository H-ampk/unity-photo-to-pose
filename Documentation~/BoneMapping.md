# Humanoid ボーンの取得と検証

`BoneMapper.TryMap` は選択されたシーン内の Animator から最大22本の Transform を読み取る。アバターの初期化、姿勢変更、Undo 登録、アセットへの保存は行わない。

## 対象と必須条件

Unity の [Animator.GetBoneTransform](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Animator.GetBoneTransform.html) に [HumanBodyBones](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/HumanBodyBones.html) を渡す。Transform 名、階層パス、左右の座標値からボーンを推測しない。Left / Right はアバター本人の左右で、画面の左右や写真の鏡像とは独立している。

|部位|本ツールの必須15本|任意7本|
|---|---|---|
|胴体・頭|Hips、Spine、Head|Chest、UpperChest、Neck|
|左腕|LeftUpperArm、LeftLowerArm、LeftHand|LeftShoulder|
|右腕|RightUpperArm、RightLowerArm、RightHand|RightShoulder|
|左脚|LeftUpperLeg、LeftLowerLeg、LeftFoot|LeftToes|
|右脚|RightUpperLeg、RightLowerLeg、RightFoot|RightToes|

Unity は Avatar の有効性と Humanoid 設定を判定する。Unity 2022.3.22f1 で [HumanTrait.RequiredBone](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/HumanTrait.RequiredBone.html) を全ボーンに対して実行し、最小セットが上記15本と一致することを EditMode テストで確認した。

本ツールでは #12 の胴体・頭の基準と四肢の方向を取得するため、この15本の実在と階層を別途検査する。有効な Avatar でもシーン上の Transform を取得できなければ失敗する。任意ボーンがなければ該当部位の計算をスキップできる。指、目、顎、衣装、髪、物理用・補助ボーンはマップに含めない。

## 呼び出し例

```csharp
if (!BoneMapper.TryMap(animator, out var map, out var diagnostics))
{
    // diagnostics の Issue と BoneId を UI に渡す。
    return;
}

// 成功時も diagnostics に任意ボーンの欠損が入る場合がある。
if (map.TryGetBone(HumanBodyBones.LeftUpperArm, out var arm) &&
    map.TryGetBone(HumanBodyBones.LeftLowerArm, out var forearm))
{
    Vector3 referenceDirection = forearm.position - arm.position;
}
```

対象一覧は `BoneMap.Required` と `BoneMap.Optional`。欠損は診断の BoneId で確認できる。TryGetBone は未対応の列挙値、未取得、破棄済み、所有者や Avatar が変わった参照に対して false と null を返す。返された Transform は Unity の実オブジェクトなので呼び出し側も取得・計算時には書き込まない。

## 階層と診断

括弧内の未割り当てボーンは飛ばす。各点から親方向にたどり、マップに含まれる最初の祖先を調べる。間の Twist や追加 Spine は許可し、反対側の腕など別の対応ボーンを経由した鎖は拒否する。

- Hips → Spine → (Chest) → (UpperChest) → (Neck) → Head
- Spine、Chest、UpperChest のいずれか → (Shoulder) → UpperArm → LowerArm → Hand
- Hips → UpperLeg → LowerLeg → Foot → (Toes)

全点が対象 Animator 配下にあり、途中に別の Avatar を持つ Animator がないことを要求する。別の衣装用リグが並存しても、選択対象の割り当て経路にない限り影響しない。

|BoneIssue|扱いと意味|
|---|---|
|MissingAnimator|失敗。未指定または破棄済み|
|InvalidSceneObject|失敗。永続アセット、無効・未ロードのシーン、プレビューシーン、Prefab Stage|
|MissingAvatar|失敗。Avatar がない。Legacy の Animation だけなら MissingAnimator|
|InvalidAvatar|失敗。Avatar.isValid が false|
|NotHumanoid|失敗。Generic など有効だが非 Humanoid|
|LookupFailed|失敗。Unity の取得 API が例外を返した|
|MissingRequiredBone|失敗。必須の Transform がない|
|MissingOptionalBone|警告。任意の Transform がない|
|DestroyedBone|失敗。取得した参照が破棄済み。API が null を返す場合は欠損として扱う|
|DuplicateBone|失敗。複数の ID が同じ Transform を参照|
|InvalidHierarchy|失敗。所有範囲外、別 Avatar 配下、または祖先関係が不正|

失敗時は map が null。成功時は診断なし、または IsWarning が true の項目のみ。任意でも割り当て済みのボーンが不正なら失敗する。Animator.enabled や activeInHierarchy だけでは除外しない。取得できない場合に Rebind や Update を強制しない。

## 後続の回転計算と適用

#12 では [PoseSchema の配列順](PoseSchema.md) に基づき、次の世界座標の組を目標方向の参考にする。左・右の順で記載する。

|対象|MediaPipe の関節番号|
|---|---|
|Hips、Spine|腰 23・24 の中点から肩 11・12 の中点へ。左右軸には腰・肩の左右差を使える|
|UpperArm|肩から肘 11→13、12→14|
|LowerArm|肘から手首 13→15、14→16|
|UpperLeg|腰から膝 23→25、24→26|
|LowerLeg|膝から足首 25→27、26→28|
|Foot|足首から足先 27→31、28→32。Toes が無くてもこの方向を使う。かかと 29・30 も参考にできる|

関節点は位置であり、そのままボーン回転にはならない。座標軸、左右、基準姿勢との差、ねじれの扱いは [PoseRetargeting.md](PoseRetargeting.md) で決める。低信頼度、非有限値、ゼロ長を計算から除外する。補助ボーンを含む実際の親とマップ上の祖先は異なる場合がある。

#13・#14 は対象変更、階層編集、シーン切替、再読み込み、ウィンドウ終了をまたいでマップを保持しない。操作ごとに選択中の Animator を再検証する。静的な Transform キャッシュはない。初期姿勢の保存、適用・復元、BlendShape 操作は担当しない。

## 検証範囲

Unity 2022.3.22f1 の合成 Humanoid で必須のみ15本と全22本を検証した。実製品の VRChat アバター、最適化済み FBX、Modular Avatar や AvaPo との組み合わせは未検証。非公開の Transform を復元する機能はない。
