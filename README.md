# PDF Workset v6.6

完全オフライン動作を前提にした、Windows x64／macOS Apple Silicon向けのPDF・画像変換とPDF編集のデスクトップアプリです。[公式ダウンロードページ](https://kenthecreator.github.io/pdf-workset/)から配布ZIPを取得できます。

v6.6では、Windowsのプレビュー画面で、PDFを開く前の画面、ページ一覧、文書上のツールバー、下部のページ移動・ズーム、右側の編集パネルをMac版の配置に合わせました。ページのドラッグ移動と、元のPDFを含む文書ごとの下書き保存にも対応しました。

v6.5では、Windowsのプレビュー版にMac版と同じ「PDF編集」「PDF変換」「OCR」の切り替えを追加しました。表示中のページを画像に保存したり、文字を認識してコピーしたりできます。

v6.4では、通常版とプレビュー版で、OS標準のフォントを優先して表示します。未導入の候補はスキップします。

v6.3では、Mac・Windowsのアプリ本体、通常版とプレビュー版、操作マニュアル、公式ダウンロードページのアイコンを更新しました。プレビュー版の「このページを画像に保存」「開く」「PDFを開く」「別名で保存」から末尾の「…」を外しました。

v6.2.2では、PDFを画像に変換するときの初期画質を「高画質」（300 dpi）に変更しました。Macのプレビュー版でもPNG・JPEGの画質を普通（200 dpi）、高画質（300 dpi）、超高画質（600 dpi）から選べます。Mac・Windowsともに、プレビュー版の「抽出」を通常版と同じ「選択ページのみ出力」に変更しました。

v6.2.1では、Macの単一PDF編集で、日本語の文字を追加して保存したPDFの埋め込みフォントにデータ長が記録されず、一部のPDF閲覧ソフトが警告を出す問題を修正しました。暗号化PDFを書き出せない場合の案内も修正しました。

v6.2では、単一PDF編集で複数ページを選んで移動・回転・削除・抽出できます。右側の「文字と図形」パネルから文字や図形を追加し、ページ上で文字を直接編集したり、複数の項目をまとめて移動したりできます。

## はじめに

ZIPを展開し、Windowsでは `PDF Workset v6.6.exe`、Apple Silicon搭載のMacでは `PDF Workset v6.6.app` を開きます。Mac版はmacOS 13以降に対応します。

- 複数ファイルの変換・結合・OCRには通常画面を使います。「保存」で途中の状態を保存し、「開く」で再開できます。元ファイルは移動せずに保管してください。
- PDFを「このアプリケーションで開く」または「プログラムから開く」で指定すると、単一PDFの編集画面になります。ページの移動・回転・削除・抽出や、文字・図形の追加ができます。
- PDF編集、画像からPDFへの変換、OCRでは、出力前にタイトルや作成者などの文書情報を設定できます。

[使い方](docs/MANUAL.md) ／ [OCRの仕様と制限](docs/SEARCHABLE_PDF.md)。ZIP内の `interactive-manual/index.html` をブラウザで開くと、Windows版の基本操作をオフラインで練習できます。

## オフラインOCR

スキャンしたPDFに、検索・選択・コピーできる文字レイヤーを追加します。原本のページの見た目を保ったPDFとして書き出すため、画像だけだった資料を検索できるようになります。

- Mac・WindowsともにPaddleOCRの認識エンジンとモデルを内蔵し、実行時のネット接続・外部送信・追加ダウンロードを必要としません。
- Tesseract、Python、GPU、.NETランタイムの別途インストールは不要です。
- Windows版はVisual C++の必要なDLLと日本語OCR用フォントもexe内に含めます。利用者による追加インストール・初回ダウンロードは不要です。
- Windows 10（1903以降）／11 x64、macOS Apple Silicon向けです。Mac版はad-hoc署名で、Appleの公証は未実施です。
- ネイティブ部品とOCRモデルは実行時に一時領域へ自動展開します。単体exeでも実行中の一時ファイルは作成されます。

[最新版のダウンロード](https://github.com/kenthecreator/pdf-workset/releases/latest) ／ [v6.6リリース内容](docs/RELEASE_DETAILS_v6.6.0.md) ／ [OCRの仕様・制限](docs/SEARCHABLE_PDF.md)

## 技術構成

通常画面は.NET 8とAvalonia、Macの単一PDF編集画面はSwiftとPDFKitで実装しています。PDFの画像化にはPDFiumとSkiaSharp、PDFの作成にはPDFsharpを使います。

[保存と再実行](docs/IMPROVEMENTS.md) ／ [Windowsビルド手順](docs/BUILD_WINDOWS.md)

## 主な機能

- PDFをページごとにPNG/JPEGへ変換
- 普通 / 高画質 / 超高画質の画質選択
- 複数ページPDF対応
- 複数PDFの一括変換
- `1,3,5-7` 形式で変換ページを指定
- パスワード付きPDFの読込（追加時にパスワード入力ポップアップを表示）
- JPEG / PNG画像を1つのPDFに結合
- A4縦、A4横、画像サイズに合わせる
- 余白あり/なし
- 複数PDFを1つのPDFに結合
- 複数ページPDFを1ページずつ別PDFに分割
- 複数ページPDFから指定ページを削除して新しいPDFを作成
- 複数ページPDFから選択ページだけを元の順番で1つのPDFとして出力
- OCR処理で検索・選択・コピーできる文字レイヤー付きPDFを作成
- PDFの言語を日本語（横書き）／日本語（縦書き）／英語／日本語・英語 混在から選択
- PDF編集時のページプレビュー表示
- ページプレビューのアイコン/リスト表示切り替え
- プレビュー上で削除ページをチェック選択
- PDFページ上への文字・テキスト追加
- テキストボックスの移動、リサイズ、コピー/貼り付け、取り消し
- OS上で利用可能なフォント選択
- 太字、下線、テキスト色、背景色の設定
- 四角形、角丸四角形、丸、線の追加
- 図形の移動、リサイズ、回転、コピー/貼り付け
- 図形の塗り潰し色、境界線の色、境界線の太さ、色なし設定
- PDF編集プレビューの拡大/縮小、Ctrl+マウスホイール、トラックパッドのピンチ操作
- Auto（初期設定）でデバイスのライト／ダーク設定に追従。手動切り替えも可能
- 2・4・6・9・16 in 1と、ページごとの移動・拡縮
- 選択ページまたは全ページを左右に90度回転
- ドラッグ＆ドロップ
- 進捗バー、完了メッセージ、分かりやすいエラー表示

## ディレクトリ構成

```text
pdf-workset/
  src/PDFWorkset/                通常画面と共通処理、Windows編集画面
  src/MacEditor/                 Macの単一PDF編集画面
  docs/BUILD_WINDOWS.md           Windows用ビルド手順
  docs/MANUAL.md               使い方マニュアル
  docs/DISTRIBUTION.md            配布ファイル構成
  docs/ARCHITECTURE.md            設計メモ
  THIRD_PARTY_LICENSES.md         使用ライブラリとライセンス一覧
```

## Windows用単体exeの作成

詳細は [docs/BUILD_WINDOWS.md](docs/BUILD_WINDOWS.md) を参照してください。

CIではMac版とWindows版を各OS上で作成します。ローカルビルドは [配布手順](docs/DISTRIBUTION.md) を参照してください。

## ライセンス

使用ライブラリとライセンスは [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) にまとめています。

アプリアイコン画像（`src/PDFWorkset/Assets/AppIcon.png` および `AppIcon.ico`）の著作権は GitHub ユーザー `kenthecreator` に帰属します。ソースコード本体のMITライセンスとは別の権利表示として扱ってください。
