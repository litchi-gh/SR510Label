<p align="center">
  <img src="src/Sr510.Label/Assets/app-256.png" width="96" alt="SR510 Label icon">
</p>

<h1 align="center">SR510 Label</h1>

<p align="center">
  キングジム「テプラ」PRO <b>SR510</b> を Windows 11 で使うための非公式ラベル作成アプリ<br>
  <sub>An unofficial Windows 11 label app for the KING JIM TEPRA PRO SR510 (USB, via WinUSB).</sub>
</p>

<p align="center">
  <a href="docs/MANUAL.md">使い方マニュアル</a> ·
  <a href="../../releases">ダウンロード</a> ·
  <a href="docs/PROTOCOL.md">通信仕様</a> ·
  <a href="CHANGELOG.md">変更履歴</a>
</p>

![メイン画面](docs/images/main-plain.png)

> [!IMPORTANT]
> - 対応機種は **SR510 のみ** です。
> - 本ソフトウェアはキングジム社とは関係のない非公式ソフトです。同社の承認・保証は受けていません。
> - 「テプラ」「TEPRA」は株式会社キングジムの登録商標です。

## なぜ作ったか

SR510 の純正ドライバは 32bit 版 Windows（Vista まで）専用で、64bit 専用の Windows 11 では使えません。
SR510 Label は、Windows 標準の **WinUSB** ドライバ経由で SR510 に直接印刷します。

![しくみ](docs/images/diagram-overview.svg)

### 実機での印刷例

<p align="center">
  <img src="docs/images/photo-sr510.jpg" width="480" alt="SR510 と、SR510 Label から 9mm テープに印刷したラベル">
  <br><sub>Windows 11 の PC から SR510 に印刷したラベル（9mm テープ）</sub>
</p>

## 特長

- 文字・QR コード／バーコード（QR、Code128、Code39、JAN-13）・画像を、ドラッグで自由に配置
- 要素ごとに文字の高さを指定。大きい文字と小さい文字（約 2mm まで）の組み合わせ
- 印刷される点（180dpi）そのままのプレビュー
- `.tlabel` 形式で保存・読み込み（画像も埋め込み）、元に戻す／やり直し
- 装着テープ幅の自動検出、テープ切れ・カバー開などのエラー表示
- Windows 11 風の画面（ライト／ダーク自動）

| | |
|---|---|
| ![作例](docs/images/example-asset.png) | ![作例](docs/images/example-mixed.png) |

## はじめかた

1. [Releases](../../releases) から `SR510Label-<バージョン>-win-x64.zip` をダウンロードして展開します。
2. SR510 を USB でつなぎ、[Zadig](https://zadig.akeo.ie/) で **SR510（USB ID `0D8A 0101`）に WinUSB を割り当てます**（最初の 1 回だけ）。
3. `SR510Label.exe` を起動して、ラベルを作って印刷します。

詳しい手順は **[使い方マニュアル](docs/MANUAL.md)** を見てください（Zadig の手順も図解しています）。

## 動作環境

- Windows 11（64bit）で動作確認済み。Windows 10（64bit）でも動く見込み（未確認）
- キングジム テプラPRO SR510（USB 接続）
- 実機での印刷確認は 9mm テープ。ほかの幅（6 / 12 / 18 / 24mm）は未確認です

## ソースからビルドする

[.NET 10 SDK](https://dotnet.microsoft.com/) が必要です。

```powershell
dotnet build SR510Label.slnx
dotnet run --project src/Sr510.Label          # アプリを起動
.\build-release.ps1                           # 配布用 zip を artifacts\ に作成
```

| パス | 内容 |
|---|---|
| `src/Sr510.Core` | WinUSB 通信、SR510 のコマンド生成、印刷手順（UI に依存しないライブラリ） |
| `src/Sr510.Label` | ラベル作成アプリ（WPF、Fluent テーマ） |
| `src/Sr510.Probe` | 実機確認用のコマンドラインツール（`info` / `listen` / `status` / `testprint`） |
| `tools/IconGen` | アプリアイコンの生成 |
| `tools/DocShots` | マニュアル用スクリーンショットの生成（画面外で描画） |
| `docs/` | マニュアル、通信仕様、画像 |

実機確認用ツールの例（WinUSB 割り当て後）：

```powershell
dotnet run --project src/Sr510.Probe -- status        # 状態を読む（印刷しない）
dotnet run --project src/Sr510.Probe -- testprint 9   # 向き確認パターンを 1 枚印刷
```

## 通信仕様

SR510 との通信手順は [docs/PROTOCOL.md](docs/PROTOCOL.md) にまとめています。
キングジム社のソフトウェアは、このリポジトリにも配布物にも含まれていません。

## ライセンス

[MIT License](LICENSE)。利用しているライブラリのライセンスは [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) を参照してください。

本ソフトウェアは無保証です。使用によって生じた損害（本体の故障、テープの損失などを含む）について、作者は責任を負いません。
