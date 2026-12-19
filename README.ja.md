# ZZZGG · ゼンレスゾーンゼロ「賭神」ブラインドボックス鑑定ツール

[简体中文](README.md) · [English](README.en.md) · [日本語](README.ja.md)

> 中身のわからないブラインドボックスの価値を読み解く。

ゼンレスゾーンゼロの「オークションハウス」モードでは、4 人のプレイヤーが中身のわからないブラインドボックスを競り合います。12×10 のマス目にいくつかのコレクションが並び、手がかりによって輪郭・レアリティ・カテゴリが少しずつ明らかになります。**いくら出すべきか**——このプログラムがそれを計算します。

画面を監視し、すでに公開されているマスの情報を読み取り、まだ隠れている部分が何でありそうかを推測して、期待値を算出します。1 回終わるごとに結果を記録し、各会場の確率を実測値に近づけていきます。

## できること

- **対局中のリアルタイム表示** — 盤面上のすべてのアイテム（レアリティ・輪郭・カテゴリ）を自動認識し、期待値・保守値・推奨入札上限を計算
- **参考評価額との比較** — ゲームが表示する評価額レンジを OCR で読み取り、プログラムの計算値と並べて確認
- **手入力** — 右側の表の「総価値」をダブルクリックで編集。入力した値はその対局の間は上書きされません
- **精算の学習** — 対局後に精算画面を読み取り、レアリティごとの個数と使用マス数を記録して確率を更新し、損益のポップアップを表示
- **図鑑** — 全 355 点のコレクション。輪郭・レアリティ・カテゴリで複数選択して絞り込み、下部に絞り込み結果の平均価値を表示
- **多言語** — 简体中文 / 繁體中文 / English / 日本語。言語パックは外部 JSON なので自分で追加できます

## クイックスタート

1. プロジェクトを clone または展開する
2. `src/publish/ZZZGG.exe` を実行（単一ファイル版。.NET のインストールは不要）
   - 必須環境：Windows 10/11 x64、**.NET 9 デスクトップランタイム**、**Windows App Runtime 1.7**、**64 ビット版 Microsoft Access Runtime**（`ZZZGG.accdb` を読むための `Microsoft.ACE.OLEDB.12.0` ドライバー。下記参照）
3. 上位ディレクトリの `ZZZGG.accdb` を自動で探します。見つからない場合は環境変数 `DUKE_DB` で指定できます
4. ゲームを**ウィンドウモード**または**ボーダーレス**で起動してください（排他フルスクリーンはキャプチャできません）。あとはプログラムが画面に追従します

## Access ドライバーが見つからない場合

本プログラムは Microsoft の Access Database Engine（ACE OLEDB、プロバイダー `Microsoft.ACE.OLEDB.12.0`）で `ZZZGG.accdb` のアイテムと評価モデルを読み込みます。Windows には標準で入っていません。Runtime が未インストール、または 32 ビット版だけの場合、ホーム・図鑑・局内の各画面に「Access データベース エンジンがありません」と表示され、クラッシュや無言の停止はしなくなりました。インストール後、画面の「再試行」を押してください。

1. Microsoft 公式ページ [Microsoft 365 Access Runtime のダウンロードとインストール](https://support.microsoft.com/office/download-and-install-microsoft-365-access-runtime-185c5a32-8ba9-491e-ac76-91cbe3ea09c9) を開きます。
2. **Which language do you need?** で日本語を選び、**64 Bit Download** をクリックします（公式リンクの遷移先は `c2rsetup.officeapps.live.com/...ProductreleaseID=AccessRuntimeRetail...platform=x64`）。
3. ダウンロードしたインストーラーを実行し、オンラインで完了するまで待ちます（数 MB のオンライン ブートストラッパーなのでネット接続が必要です）。
4. ZZZGG に戻って「再試行」を押します。表示が消えない場合はプログラムを再起動してください。

> **ダウンロードしたファイル名が `OfficeSetup.exe` で、説明が Microsoft 365 and Office なのはなぜ？**
> 正常です。現在の Access Runtime は Office と共通のクリック実行（Click-to-Run）ブートストラッパーを使います。リンクの製品 ID は `AccessRuntimeRetail` なので、インストールされるのは Access Runtime（Access Database Engine の OLEDB/ODBC/DAO を含む）だけであり、Microsoft 365 / Office 一式ではありません。既存の Office を置き換えることもありません。ファイルには Microsoft Corporation の有効なデジタル署名があります。

注意：
- ZZZGG は x64 アプリなので **64 ビット版** Access Runtime をインストールしてください。32 ビット版だけではプロバイダー未登録のままです。
- Access を含む 64 ビット版 Microsoft 365 や Access 2016 以降が導入済みなら、通常はドライバーも既にあります。
- 他のクリック実行版 Office がある場合、Runtime はその Office のバージョンに合わせてインストールされます。

## ディレクトリ構成

```
ZZZGG/
├─ ZZZGG.accdb          データベース：コレクション 355 点 + レアリティ/カテゴリ辞書 + 設定
├─ assets/
│  ├─ images/           コレクション画像 355 枚（ファイル名は ImageFile 列に対応）
│  └─ types/            カテゴリアイコン 6 個（ファイル名 = カテゴリ名）
├─ src/                 C# WinUI3 アプリケーション
│  ├─ Core/             認識と評価のエンジン（グリッド位置推定、マス解析、型マッチング、OCR）
│  ├─ Pages/            メイン / 対局中 / 図鑑 / 設定
│  ├─ Services/         設定、テーマ、多言語、確率ストア
│  ├─ languages/        外部 JSON 言語パック（公開時に exe の隣へコピー）
│  └─ publish/          ビルド出力
├─ tools/               データベース構築・インポート用スクリプト（Python / PowerShell）
├─ build/publish.ps1    ワンショット公開スクリプト
├─ docs/DEVELOPMENT.md  開発メモ：認識ロジックの調整過程と、踏んだ落とし穴の記録
└─ data/                実行時に生成（settings / stats / probability）、gitignore 済み
```

## データの出典

コレクションのデータは、オープンソースの [dukezzz 図鑑](https://github.com/) リポジトリの `auction-catalog.json` から `tools/import_auction.py` でインポートしています。アイコンも同時に PNG へ変換して `assets/images/` に保存します。あのリポジトリは約 950 MB と大きいため同梱していません。再インポートする場合はプロジェクト直下に clone してください。

## ソースからビルド

```powershell
# コンパイル
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" `
  ZZZGG.csproj /t:Restore,Build /p:Configuration=Debug /p:Platform=x64

# 単一ファイル版を公開（languages/ を exe の隣へ自動コピー）
./build/publish.ps1
```

.NET 9 SDK、Windows App SDK 1.7、Visual Studio（AppxPackage の MSBuild タスク用）が必要です。

## デバッグ用スイッチ

| 環境変数 | 効果 |
|---|---|
| `DUKE_IMAGE=<画像パス>` | 画面キャプチャをせず、画像を「画面」として再生 |
| `DUKE_START=main\|auction\|catalog\|settings` | 指定したページから起動 |
| `DUKE_DB=<accdb パス>` | データベースファイルを明示指定 |
| `DUKE_ACE_PROVIDER=<プロバイダー>` | デバッグ専用：別のプロバイダー名を使う（存在しない名前にすると Access ドライバー欠如を再現） |

## 既知の制限

- 排他フルスクリーンではキャプチャできません。ウィンドウモードかボーダーレスを使用してください
- 参考評価額は OCR で読み取ります。フォントや解像度が大きく異なると読めない場合があります（読めないときは `—` と表示）
- 確率は「事前確率」で、初期値は一様分布です。実プレイのデータで徐々に校正する必要があります——「精算の学習」はそのための機能です

## 謝辞

データソースを提供してくださった **@dotty77** 氏に特別な感謝を（[dukezzz-pages-test](https://github.com/dotty77/dukezzz-pages-test)）。355 点のコレクションの名前・画像・輪郭・レアリティ・カテゴリ・価格は、すべてこの公開図鑑のデータに基づいています。

## 免責事項

本プログラムで使う確率は、大量のプレイ観察から導いたものです。本プロジェクトはゲームのソースコードに一切触れていません。

本プロジェクトは学習および個人研究のためのものであり、HoYoverse / ゼンレスゾーンゼロ公式とは関係ありません。

「全自動化」について：**本プロジェクトを全自動入札 AI に進化させる予定はありません。** 現在のバージョンには、キャラクタースキルのデータも、入札情報のデータも、AI による意思決定アルゴリズムも含まれていません。やることはひとつ——見えている盤面を 1 つの数字に変えることだけです。この余白は、能力ある方の探索に委ねます。

## ライセンス

MIT
