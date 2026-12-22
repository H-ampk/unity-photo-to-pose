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

1. 操作時点のマップから `TryCaptureRest` で基準のローカル／ワールド姿勢を保存する。
2. 各点を Unity 軸へ写し、visibility と presence の小さい方が 0.5 未満、非有限、長さ 1e-5 未満の方向は使わない。この段階は座標変換であり、Quaternion による回転ではない。
3. 基準の骨方向（マップ上の子、または頭なら最も近いマップ祖先からの方向）と目標方向から `Quaternion.FromToRotation` で swing だけを求め、基準のねじれは残す。
4. 親から子の順に世界回転を求め、実際の親（Twist など未マップの Transform を含む）のワールド回転の逆を掛けてローカル回転にする。未マップの中間ボーンは基準のローカル回転のまま、祖先の回転だけを伝える。
5. 手ボーンは手指が v0.3.0 のため計算しない。任意ボーンが無ければその部位をスキップする。

骨方向は正規化するので、写真の人物とアバターの骨長が違っても方向だけを合わせる。同じ `PoseRest` から計算し直す限り、適用後の姿勢を基準にしないので反復で回転は累積しない。

|対象|目標方向|
|---|---|
|Hips|上記の腰・肩フレーム|
|Spine、Chest、UpperChest|腰中点から肩中点|
|Neck、Head|肩中点から鼻 0|
|Shoulder|肩中点から同側の肩 11 または 12|
|UpperArm|肩から肘 11→13、12→14|
|LowerArm|肘から手首 13→15、14→16|
|UpperLeg|腰から膝 23→25、24→26|
|LowerLeg|膝から足首 25→27、26→28|
|Foot|足首から足先 27→31、28→32|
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

`TrySolve` は一部のボーンをスキップしても、1本以上解けていれば true を返す。スキップした ID は `PoseSolution.WasSkipped` で確認できる。マップや Avatar が基準取得時と違う場合は false。

## 検証範囲

合成 Humanoid で T ポーズ、片腕挙上、肘・膝の曲げ、前後、異なるスケール、ボーン軸のねじれ、低信頼度、ゼロ長、必須のみのリグ、schema v1 と v2 の同一世界座標からの回転一致を EditMode で確認する。実写の `pose.jpg` は座標軸の決定に使い、製品アバターへの適用は #13 以降。足の接地、手動補正、鏡像の自動判定は対象外。
