# 関節方向から Humanoid のローカル回転へ

`PoseRetargeter` は検証済みの世界座標33点と `BoneMap` から、基準姿勢に対するローカル回転を計算する。schema v1 と v2 は同じ `worldLandmarks` を使い、v2 の `imageLandmarks` は回転計算に使わない。Transform への書き込み、位置・スケールの変更、Undo、リセットは行わない。適用と Reset は [PoseApplication.md](PoseApplication.md) を参照。

## 座標系と左右

公開サンプル `pose.jpg` を Pose Landmarker Full float16 v1、MediaPipe 0.10.21、CPU で推定し、世界座標と正規化画像座標を照合した。左右反転した同じ画像でも測定した。

|軸|MediaPipe 世界座標|Unity|
|---|---|---|
|左右|+X が被写体本人の左。非反転の正面相当では画像右と一致しやすい|本人の左ボーンへ、番号で対応する。座標の符号では左右を決めない|
|上下|+Y が下。鼻は負、足首は正|`-Y` して +Y を上にする|
|奥行き|鼻・つま先側が負。カメラ側・被写体の前方|`-Z` して +Z をアバター前方にする|

変換は `(x, y, z) → (-x, -y, -z)`。これは MediaPipe 世界座標から Unity 座標への写像であり、行列 `diag(-1, -1, -1)` の行列式は -1 なので、数学的な回転（行列式 +1 の直交変換）ではない。方向ベクトルも同じ写像で Unity 側へ移し、その後のボーン回転は `Quaternion.FromToRotation` など行列式 +1 の回転として計算する。符号変換は `pose.jpg` の実測に合わせてあり、この文書では変更しない。MediaPipe の Left / Right は本人の左右であり、`LeftUpperArm` などへそのまま渡す。画面の左右や写真の鏡像とは独立している。左右反転した `pose.jpg` では、推定器が画像右の肩を Left と返す例があり、鏡像写真の解剖学的な左右は保証しない。

ルートの向きは、左腰23から右腰24へのベクトルを右軸、腰中点から肩中点へのベクトルを上軸として `LookRotation` する。基準姿勢でも同じ軸を大腿と頭から作り、その差を Hips の世界回転へ掛ける。

## 回転の計算

1. 操作時点のマップから `TryCaptureRest` で基準のローカル／ワールド姿勢を保存する。適用後にキャッシュが無い場合は、保存済み Baseline のローカル回転で対象ボーンを置き換え、親の完全な `Matrix4x4` と各ローカル TRS の積でワールド位置と回転をメモリ上で再構成する。非一様スケールと回転が混在する階層、未マップ中間ボーンも含める。回転は Unity の `Transform.rotation` と揃える。この経路は Transform を書き換えない。
2. 各点を Unity 軸へ写し、visibility と presence の小さい方が 0.5 未満、非有限、長さ 1e-5 未満の方向は使わない。この段階は座標変換であり、Quaternion による回転ではない。
3. 基準の骨方向（マップ上の子。Foot で Toes が無いときは足の未マップ子、それも無ければ `Quaternion.Inverse(restRot) * restForward` で求めた連続的なローカル前方）と目標方向から `Quaternion.FromToRotation` で swing だけを求め、基準のねじれは残す。
4. Head は swing ではなく、耳または目と鼻から作った目標フレームを、基準のキャラクターフレームと基準の Head ワールド回転へ写す。Neck 適用後の親ワールドでローカルへ戻すので、親の回転を二重に掛けない。
5. 親から子の順に世界回転を求め、実際の親（Twist など未マップの Transform を含む）のワールド回転の逆を掛けてローカル回転にする。未マップの中間ボーンは現在のローカル回転のまま、祖先の回転だけを伝える。
6. 手ボーンは手指が v0.3.0 のため計算しない。任意ボーンが無ければその部位をスキップする。低信頼度などでスキップしたボーンは Transform を書き換えず、子のローカル回転はスキップした親の実際の回転から求める。Neck と Head は必要な顔ランドマークの信頼度が足りなければ現状の姿勢を維持する。

骨方向は正規化するので、写真の人物とアバターの骨長が違っても方向だけを合わせる。同じ `PoseRest` から計算し直す限り、適用後の姿勢を基準にしないので反復で回転は累積しない。

|対象|目標方向|
|---|---|
|Hips|上記の腰・肩フレーム|
|Spine、Chest、UpperChest|腰中点から肩中点|
|Neck|肩中点から耳中点。耳が使えなければ目中点 2 と 5|
|Head|耳 7→8（不足時は目 2→5）を右軸、耳または目の中点から鼻 0 を前軸としたフレーム|
|Shoulder|肩中点から同側の肩 11 または 12|
|UpperArm|肩から肘 11→13、12→14|
|LowerArm|肘から手首 13→15、14→16|
|UpperLeg|腰から膝 23→25、24→26|
|LowerLeg|膝から足首 25→27、26→28|
|Foot|足首から足先 27→31、28→32。Toes が無くてもこの方向へ合わせる|
|Toes|かかとから足先 29→31、30→32|

## 呼び出し例

```csharp
if (!BoneMapper.TryMap(animator, out var map, out _) ||
    !PoseRetargeter.TryCaptureRest(map, out var rest) ||
    !PoseRetargeter.TrySolve(pose, map, rest, out var solution))
    return;

if (solution.TryGetLocalRotation(HumanBodyBones.LeftUpperArm, out var rotation))
{
    // PoseApplier がまとめて適用する。ここでは Transform を書き換えない。
}
```

`TrySolve` は一部のボーンをスキップしても、1本以上解けていれば true を返す。スキップした ID は `PoseSolution.WasSkipped` で確認でき、理由は `TryGetSkipReason` で任意ボーン欠損、低信頼度、方向不正、計算失敗、手指未対応を区別できる。マップや Avatar が基準取得時と違う場合は false。

## 検証範囲

合成 Humanoid で T ポーズ、直立、左右非対称、戦士のポーズ、頭部の左右回転、片腕挙上、肘・膝の曲げ、前後、異なるスケール、非一様スケールと回転が混在する階層、異なる初期ボーン回転、ボーン軸のねじれ、低信頼度、ゼロ長、UpperChest と Toes の欠損、必須のみのリグ、子も Toes も無い Foot、30度と45度傾いた Foot 軸、スキップした親のあとの再適用、手動編集した親、未マップ中間ボーン、反復適用、schema v1 と v2 の同一世界座標からの回転一致を EditMode で確認する。実写の `pose.jpg` は座標軸の決定に使い、製品アバターへの適用は #13 以降。足の接地、手動補正、鏡像の自動判定は対象外。
