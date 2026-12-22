# Unity Photo to Pose

## 日本語

VRChatの撮影や改変に向け、参考写真から既存のHumanoidアバターにポーズを付ける無料のUnity Editor拡張を開発しています。WindowsのCPUで処理し、写真を外部に送信せず、有料APIも使わない設計です。

**現在は初期構成のみです。** Tools > Photo to Pose、画像読み込み、AI推論、ポーズ適用、保存は未実装です。モデルやPython環境は付属しません。

開発用に構成を確認するには、リポジトリを取得し、別の検証用Unityプロジェクトで Package Manager の「Add package from disk」からルートの package.json を選びます。対応バージョンと導入動作は検証待ちです。

## English

A free, open-source Unity Editor extension that converts reference images into humanoid avatar poses using local AI.

**Scaffold only.** The planned workflow targets VRChat photography and avatar editing on Windows CPUs. Images will stay local. There is no menu, image loader, inference, retargeting or export yet. No Python environment or model is included.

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
