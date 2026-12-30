# 文字と図形が重なる原稿の回帰テスト

入力は OfficeDiff-4.6.9-MixedTests.zip に収録しています。アプリのビルドには不要です。空白判定、時間計測、比較領域の画素検証は試験 ZIP の WHITESPACE.md を参照してください。
同 ZIP を展開し、4.6.9 の EXE を run フォルダーに置きます。このディレクトリのソースで再実行する場合は展開先の同名のファイルを差し替えます。

展開先で以下をコマンドプロンプトから実行してください。標準の 104 ケースに加え、反復試験 48 回と旧 Word の追加試験 2 ケースを実行します。
入力ファイルを変更した場合は SHA-256 の照合で失敗します。
検証用の Python は 3.9 以降を推奨します。assert を使うため -O は指定しないでください。

~~~bat
chcp 65001
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
"%CSC%" /nologo /platform:x64 /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /out:Matrix.exe Matrix.cs
"%CSC%" /nologo /platform:x64 /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /out:Repeat.exe Repeat.cs
Matrix.exe doc ppt xls vsd > complete.tsv 2> errors.txt
Repeat.exe > reps.tsv 2> repeat-errors.txt
python verify.py complete.tsv reps.tsv
~~~

追加の観察用に Gui.cs、Pixels.cs、MixedTime.cs を収録しています。これらは上のコンパイル手順でソース名と出力名を変え、Gui.cs には /r:System.Windows.Forms.dll も追加して実行します。

~~~bat
Gui.exe > ui.tsv
Pixels.exe doc docx ppt pptx xls xlsx vsd vsdx > pixels.tsv
MixedTime.exe run\OfficeDiff-4.6.9-Windows-x64.exe > times.csv
~~~

Gui は各形式で一覧を閉じたまま読み込み、開いた後も件数が変わらないことを確認し、6 箇所を順に選択します。撮影中はウィンドウを操作しないでください。Pixels の出力は形式、ケース、回、差分数、画面の変更画素数と外接矩形、比較用画像の変更画素数と外接矩形、幅、高さです。図形を属性で比較する場合、比較用画像での変化は 0 です。MixedTime はバージョン、回、拡張子、先頭表示の準備時間、さらに再検索するまでの累計時間、差分件数を出力します。時間はミリ秒単位で、0 回目は初期化用です。

## 単語の変更と表の追加・削除

追加試験は 50 ケースです。native 内の 40 ファイルを使い、Word の単語の置換、追記、削除、空白、色、長い語への変更、最終ページの別の変更を新旧両形式で検証します。Word、Excel、PowerPoint の表では列・行・両方の追加と削除を新旧両形式で試します。全ケースで画面の強調とバックグラウンド検索の内容を照合します。Visio の図形による表は別途ソースの tests/GridTests.cs で試験します。

~~~bat
if not exist extended mkdir extended
"%CSC%" /nologo /platform:x64 /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /out:Extended.exe Extended.cs
Extended.exe > extended.tsv 2> extended-errors.txt
python verify_extended.py
~~~

生成済みの試験文書を使うため、Office や LibreOffice は不要です。Windows 上での実際の Office 起動、編集、保存はこの試験には含みません。

## 複雑な表などの追加試験

complex 内の原稿を使い、前項でビルドした Extended.exe を以下のように実行します。0 が変更前、1 が変更後で、rev は両ファイルの入力順を逆にした場合です。36 ケースで内容、変更の方向と件数、強調枠、検索と表示の一致を検査します。表の移動では、移動前後の行番号、列番号と変更セルの文字も確認します。

~~~bat
if not exist extended mkdir extended
Extended.exe --complex > complex.tsv 2> complex-errors.txt
python verify_complex.py
~~~

- Word の .doc と .docx では、長い段落の先頭と末尾、段落の分割・結合、同じ語句の削除と別の語句の挿入、入れ子の表、3ページの表、並べ替えを試します。
- Excel の .xls と .xlsx では行・列の同時移動、移動したセルの変更、セルを結合した範囲だけの変更を試します。
- PowerPoint の .ppt と .pptx では行・列の同時移動と移動したセルの変更を試します。
- Visio の規則的な図形の表は、ソースの tests/ComplexTests.cs で生成した .vsdx を使います。旧 .vsd は従来の混合原稿試験の対象です。

## 4.6.9 の画面の再現

試験 ZIP の展開先で実行してください。demo フォルダーに確認用の原稿があります。撮影中はほかのウィンドウを重ねず、アプリが見える状態にしてください。画面の保存先は shots です。試験環境では 1622 × 1012 ピクセル、96 dpi の画面を使用しました。

~~~bat
"%CSC%" /nologo /platform:x64 /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /out:Gallery.exe Gallery.cs
Gallery.exe 4.6.9 stock demo\在庫管理表_更新前.xlsx demo\在庫管理表_更新後.xlsx
Gallery.exe 4.6.9 home demo\在庫管理表_更新前.xlsx demo\在庫管理表_更新後.xlsx
Gallery.exe 4.6.9 pages demo\移行手順書_初版.docx demo\移行手順書_改訂版.docx
Gallery.exe 4.6.9 flow demo\申請フロー_変更前.xlsx demo\申請フロー_変更後.xlsx
~~~

## 巨大シートの動作確認

原稿の作成にのみ Python 3.9 以降と XlsxWriter を使います。large フォルダーで同名の試験原稿を上書きします。500 万セルの試験は比較時に一時ファイルを使うため、十分な空き容量を確保してください。

~~~bat
pushd large
python fixtures.py dense sparse
popd
"%CSC%" /nologo /platform:x64 /codepage:65001 /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /out:Huge.exe Huge.cs
Huge.exe 4.6.9 dense large\dense-0.xlsx large\dense-1.xlsx AX100000
Huge.exe 4.6.9 sparse large\sparse-0.xlsx large\sparse-1.xlsx XFD1048576
~~~

ウィンドウを検出してから最初の索引ができるまでが ready、番地を入力してから対象の表示データを読み終えるまでが jump、末尾移動と一覧を閉じる操作を含めて全範囲の検索が完了するまでの累計が complete です。いずれもミリ秒単位です。peakRSS は検索完了時点で観測したプロセスの最大ワーキングセットのバイト数です。プロセスの起動時間は含みません。

## 配布用 EXE の外部操作試験

Linux の独立した Xvfb で、Mono、X11、XTest、Python 3、XCB 対応の Pillow と日本語フォントを使います。試験 ZIP の展開先で実行します。座標と表示色を検証するので、指定した仮想画面でのみ実行してください。Windows での製品利用にはこれらの試験用ツールは不要です。

~~~sh
xvfb-run -a -s "-screen 0 1622x1012x24 -dpi 96" python3 -u desktop.py 4.6.9
~~~

別プロセスの EXE に対して XTest から入力を送り、画面の色や描画領域、左右の位置変化、選択行と終了コードを確認します。ウィンドウマネージャーのない Xvfb のため、最後は WM_DELETE_WINDOW で通常のウィンドウ終了を要求します。試験が途中で止まった場合は shots に保存された画面を確認してください。

## 操作とメモリの確認

ソース ZIP で `build.cmd test --concurrency` を実行すると、空白の扱い、非同期操作、表示データの破棄を含む試験を実行できます。全体は `build.cmd test --ui` です。

試験 ZIP の展開先で Lifecycle.cs を Gui.cs と同じ参照構成でコンパイルし、`Lifecycle.exe svn` を実行します。既定では新旧 8 形式を 3 周します。4.6.9 の配布試験では第 3 引数を 16 にして 2 周ずつ実行しました。最初の周は厳密比較で編集し、2 周目は空白無視で編集します。各回で保存後に 9 回切り替え、左右の表示と差分件数を確認します。最初の比較は SVN と同じ 4 引数で開き、以降は選択画面に戻って通常の 2 ファイル比較を行います。編集処理は起動先のパスを記録するテスト用処理を使い、別ファイルを保存先に置換します。ログは起動方法、回、拡張子、作業メモリ（KiB）、スレッド数、ファイル記述子数（Windows ではハンドル数）の順です。

Lifecycle.exe の第 1 引数は svn（4 引数で起動）または local（通常の 2 引数で起動）です。第 2 引数はバージョン番号、第 3 引数は繰り返し回数で、既定値は 4.6.9 と 24 です。保存の前後でセッションと表示データ、左右の文書とページへの弱参照を記録します。ホームに戻り、試験側でメモリ回収を要求した後に残ったものの通し番号を出力します。最後の観測で残っていれば失敗します。

Contents.cs は配布ファイルに格納したライブラリ、ライセンス、サンプルをソース ZIP と照合します。第 1 引数に EXE、第 2 引数にソースのルートを指定します。modules.py は同じルートを引数に受け取り、現在のディレクトリへ modules.csv を書きます。文書の読み込みと外部操作の担当箇所を検査しています。

FaultProbe.cs と crash.py は Linux の検証環境用です。新しく展開した試験専用ディレクトリで実行します。権限を制限した原稿と不完全な ZIP を用意する例を示します。crash.py は上記の dense 原稿を使用し、自分で起動した比較プロセスだけを強制終了します。通常の編集や比較で実行する必要はありません。

~~~sh
mcs -platform:x64 -r:System.Core -r:System.Windows.Forms -r:System.Drawing Lifecycle.cs
mcs -platform:x64 -r:System.Core -r:System.IO.Compression Contents.cs
mcs -platform:x64 FaultProbe.cs
exe=run/OfficeDiff-4.6.9-Windows-x64.exe
xvfb-run -a mono Lifecycle.exe svn
mono Contents.exe "$exe" /path/to/OfficeDiff-4.6.9
cp data/base.xlsx forbidden.xlsx
chmod 000 forbidden.xlsx
printf PK > broken.xlsx
xvfb-run -a mono FaultProbe.exe "$exe"
chmod 600 forbidden.xlsx
rm forbidden.xlsx broken.xlsx
xvfb-run -a python3 crash.py 4.6.9
~~~

## 参照の解放の確認

Retention.cs は 8 形式の比較と先頭表示を 5 周し、破棄したセッションと表示データへの参照が解放されたかを弱参照で観測します。観測用のメモリ回収は試験プロセスだけで実行します。第 2 引数を省くと、各周の読み取り処理を行った呼び出し側スレッドの終了を待ちます。第 2 引数に direct を付けると同じスレッドで繰り返します。初回の調査に使ったプログラムは試験 ZIP の results/initial にあります。

~~~sh
mcs -platform:x64 -r:System.Core Retention.cs
xvfb-run -a mono Retention.exe run/OfficeDiff-4.6.9-Windows-x64.exe
xvfb-run -a mono Retention.exe run/OfficeDiff-4.6.9-Windows-x64.exe direct
~~~

初回の診断で残った参照を調べるには、同じ試験 ZIP の展開先で次のように実行します。RetentionCaller は初回のプログラムを変更せず読み込み、診断中に参照が残った場合に限りその通知を捕捉します。元の Main が終了した直後と、同じスレッドで再度メモリ回収した後に、同じ弱参照を数えます。末尾の番号は 1 から始まる比較の通し番号です。

~~~sh
mcs -platform:x64 -optimize+ -out:results/initial/Retention.exe results/initial/Retention.cs
mcs -platform:x64 -optimize+ RetentionCaller.cs
xvfb-run -a mono RetentionCaller.exe results/initial/Retention.exe run/OfficeDiff-4.6.9-Windows-x64.exe
~~~


## 参照元を特定する追加診断

Linux x64 の Mono 6.12、対応する開発用ヘッダー、GCC を使います。試験用プロファイラー pairroots.c は、対象プロセスでの全世代メモリ回収時に、比較結果とセッションへの参照元を出力します。製品には組み込みません。次のコマンドは試験 ZIP の展開先で実行します。上記の Lifecycle.exe と results/initial/Retention.exe を事前にビルドしてください。

~~~sh
gcc -O2 -shared -fPIC -I/usr/include/mono-2.0 -o libmono-profiler-pair.so pairroots.c
export LD_LIBRARY_PATH="$PWD:$LD_LIBRARY_PATH"
xvfb-run -a mono --profile=pair Lifecycle.exe svn 4.6.9 3
xvfb-run -a mono --profile=pair results/initial/Retention.exe run/OfficeDiff-4.6.9-Windows-x64.exe
~~~

index は試験で弱参照を作成した PagePair の通し番号です。outgoing はそのオブジェクトから他のオブジェクトへの参照数です。depth=0 は直接の参照元、main-stack はメインスレッドのスタック領域にあるメモリ回収の起点を表します。truncated=1 なら集計上限を超えたため、判定には使用しません。各観測で 2 回メモリを回収します。ワーカースレッドの終了時処理が残ることがあるため、2 回目の直後に出力する opens 行と照合します。

初回の診断プログラムは、試験自身が完了済みのタスクを保持した場合でも、結果を格納するオブジェクトが 1 件あれば例外で終了します。元の条件での再現用です。比較結果に文書への参照が残るかは outgoing と Lifecycle.exe の弱参照で別々に確認します。詳細は REVIEW.md に記載しています。
