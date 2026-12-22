# Unity Photo to Pose

## 日本語

VRChatの撮影や改変に向け、参考写真から既存のHumanoidアバターにポーズを付ける無料のUnity Editor拡張を開発しています。WindowsのCPUで処理し、写真を外部に送信せず、有料APIも使わない設計です。

[Python CLI](Documentation~/Setup.md) でPNG/JPEGから33点を推定できます。Unity の **Tools > Photo to Pose** で画像の選択・プレビュー、シーン内の Humanoid Animator の確認、Python とモデルのパス設定ができます。環境確認、推論連携、ポーズ適用、リセットは未接続です。モデルやPython環境は付属しません。

開発用に構成を確認するには、リポジトリを取得し、別の検証用Unityプロジェクトで Package Manager の「Add package from disk」からルートの package.json を選びます。Unity 2022.3.22f1 で検証しています。プレビューは 32 MiB、16,777,216 画素、各辺 8192 px（GPU の上限が低い場合はその値）までです。プレビューは JPEG の APP1 と PNG の eXIf から EXIF Orientation（1〜8）を読み、元画像を変更せずに向きを補正します。情報がない場合や解析できない場合は元の向きを使用します。

## English

A free, open-source Unity Editor extension that converts reference images into humanoid avatar poses using local AI.

The [Python CLI](Documentation~/Setup.md) estimates 33 landmarks locally on Windows CPUs. Open **Tools > Photo to Pose** to preview a photo, select a scene Humanoid Animator and configure Python and model paths. Environment checks, estimation in Unity, Apply and Reset are disabled. No Python environment or model is included.

To inspect the package, clone this repository and select its package.json via Package Manager → Add package from disk in a separate test project. Installation and supported versions await validation.

## Roadmap / 開発予定

| Version | Scope / 範囲 |
| --- | --- |
| [0.1.0](https://github.com/H-ampk/unity-photo-to-pose/issues/1) | Local pose estimation, Undo and reset / 基本機能 |
| [0.2.0](https://github.com/H-ampk/unity-photo-to-pose/issues/2) | Pose correction / 姿勢補正 |
| [0.3.0](https://github.com/H-ampk/unity-photo-to-pose/issues/3) | Hands and fingers / 手指 |
| [0.4.0](https://github.com/H-ampk/unity-photo-to-pose/issues/4) | Clips and presets / 保存 |
| [1.0.0](https://github.com/H-ampk/unity-photo-to-pose/issues/5) | Bilingual UI and distribution / 日英UIと配布 |

[MVP plan / 実装計画](Documentation~/MVP.md) · [MIT](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

Keep main stable. Use feature branches, Conventional Commits and reviewed PRs. Merge only after explicit approval. Report untested cases separately.
