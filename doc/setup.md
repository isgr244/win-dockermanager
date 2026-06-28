# セットアップガイド

このガイドでは Docker Manager を初めて使う際のセットアップ手順を説明します。

---

## 1. 前提条件の確認

### 1-1. WSL 2 の有効化

PowerShell（管理者）で以下を実行してください。

```powershell
wsl --install
```

インストール後に再起動が必要な場合があります。すでに WSL 2 が使えている場合はスキップしてください。

バージョンの確認:

```powershell
wsl --version
```

`WSL バージョン: 2.x.x` が表示されれば OK です。

### 1-2. Ubuntu のインストール

```powershell
wsl --install -d Ubuntu
```

インストール後、Ubuntu が起動してユーザー名とパスワードの設定を求められます。設定してください。

インストール済みのディストリビューションを確認するには:

```powershell
wsl --list --verbose
```

### 1-3. WSL Ubuntu 内に Docker Engine をインストール

Ubuntu のターミナルを開き、以下を実行します。

```bash
# パッケージの更新
sudo apt-get update

# 必要なパッケージのインストール
sudo apt-get install -y ca-certificates curl gnupg lsb-release

# Docker の公式 GPG キーを追加
sudo install -m 0755 -d /etc/apt/keyrings
curl -fsSL https://download.docker.com/linux/ubuntu/gpg | \
  sudo gpg --dearmor -o /etc/apt/keyrings/docker.gpg
sudo chmod a+r /etc/apt/keyrings/docker.gpg

# Docker リポジトリを追加
echo \
  "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.gpg] \
  https://download.docker.com/linux/ubuntu $(lsb_release -cs) stable" | \
  sudo tee /etc/apt/sources.list.d/docker.list > /dev/null

# Docker のインストール
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin

# 現在のユーザーを docker グループに追加（sudo なしで使えるようにする）
sudo usermod -aG docker $USER
newgrp docker
```

### 1-4. Docker の動作確認

```bash
docker info
docker compose version
```

エラーなく表示されれば OK です。

> **注意:** WSL を再起動した場合、Docker デーモンが自動起動しないことがあります。
> その場合は Ubuntu で `sudo service docker start` を実行してください。
> 自動起動させる場合は `/etc/wsl.conf` に以下を追記します:
> ```ini
> [boot]
> command = service docker start
> ```

### 1-5. .NET 10 ランタイムのインストール（Windows 側）

Docker Manager は Windows 上で動く .NET 10 アプリです。
Microsoft の公式サイトから **.NET 10 ランタイム**（または SDK）をダウンロードしてインストールしてください。

インストール確認:

```powershell
dotnet --version
```

---

## 2. Docker Manager のセットアップ

### 2-1. アプリの起動

`DockerManager.exe` を実行してください。

### 2-2. WSL 設定を行う

1. ツールバーの **「設定」** ボタンをクリックします
2. 左ナビゲーションの **「WSL設定」** を選択します

**WSL ディストリビューション名**
`wsl --list` で表示される名前を入力します（通常は `Ubuntu`）。

**docker コマンドパス**
通常は `docker` のままでかまいません。フルパスが必要な場合は `/usr/bin/docker` などを指定します。

**接続テスト**
「接続テスト」ボタンをクリックすると WSL への接続と Docker の応答を確認できます。

### 2-3. スキャンフォルダを設定する

同じ **「WSL設定」** 画面の「スキャンフォルダ」セクションで追加します。

- WSL パスを直接入力して「追加」ボタンをクリックします（例: `/home/user/docker`）
- サブフォルダも再帰的にスキャンされます

### 2-4. 保存と確認

「保存」ボタンをクリックして設定を保存します。
ツールバーの「更新」ボタンをクリックすると、スキャンフォルダ内のプロジェクトが一覧に表示されます。

---

## 3. プロジェクトの基本操作

### コンテナの起動・停止

1. 一覧からプロジェクトを選択します
2. ツールバーの起動 / 停止 / 再起動 ボタンをクリックします
3. コンソールウィンドウが開き、コマンドの出力がリアルタイムで表示されます

### ログの確認

プロジェクトを選択して「ログ」ボタンをクリックすると、`docker compose logs --follow` の出力がストリーミング表示されます。

### エクスプローラーで開く

プロジェクトを選択して「エクスプローラー」ボタンをクリックすると、プロジェクトのフォルダが Windows エクスプローラーで開きます。

### ターミナルで開く

プロジェクトを選択して「ターミナル」ボタンをクリックすると、プロジェクトフォルダをカレントディレクトリとして WSL ターミナルが開きます（Windows Terminal がある場合は優先して使用します）。

### サービスの詳細確認

画面下部の詳細パネルに選択中のプロジェクトのサービス一覧（状態・ポート番号）が表示されます。Web ポートはリンクになっており、クリックするとブラウザで開きます。

---

## 4. スキャン対象外プロジェクトの管理

「更新」実行時に `docker ps -a` のコンテナラベルを確認し、スキャンフォルダに存在しないが
Docker が起動しているプロジェクトを自動検出します。

- 一覧の末尾に**グレー行**として表示されます
- 行を選択すると「**プロジェクト削除**」ボタン（赤）のみ表示されます
- 削除ボタンを押すと以下を順次実行します:
  1. コンテナ停止（`docker stop`）
  2. コンテナ削除（`docker rm`）
  3. ネットワーク削除（`docker network rm`）
  4. ボリューム削除（`docker volume rm`）

> **注意:** ボリューム削除はデータも消えます。重要なデータがある場合は事前にバックアップしてください。

---

## 5. カスタムボタン

設定画面の **「カスタムボタン」** 項目で任意のコマンドを実行するボタンを作成できます。

- **ボタン名**: ツールバーに表示されるラベル
- **アイコン画像**: PNG / ICO 等の画像ファイルを指定（省略可）
- **実行コマンド**: 複数行記述でき、各行を順番に WSL bash で実行します

例:

```
echo デプロイ開始
docker compose -f /home/user/myapp/docker-compose.yml pull
docker compose -f /home/user/myapp/docker-compose.yml up -d
```

---

## 6. プロジェクト情報ファイル

`docker-compose.yml` と同じ場所に `docker-manager.txt` を置くと、一覧に表示されるシステム名と説明を設定できます。

```
name=マイアプリ
description=本番環境の web + db スタック
```

---

## 7. トラブルシューティング

### 「Docker (WSL:Ubuntu): 停止中」と表示される

Ubuntu で Docker が起動していない可能性があります。

```bash
# Ubuntu 内で実行
sudo service docker start
```

### プロジェクトが一覧に表示されない

1. 「WSL設定」でスキャンフォルダが正しく設定されているか確認します
2. 指定したフォルダ内に `docker-compose.yml` または `compose.yml` が存在するか確認します
3. ツールバーの「更新」ボタンをクリックします
4. 「接続テスト」ボタンで WSL と Docker への接続を確認します

### `wsl.exe` が見つからない / 実行できない

WSL 2 が正しくインストールされていない場合があります。`wsl --status` で状態を確認してください。

### ディストリビューション名が分からない

```powershell
wsl --list --verbose
```

NAME 列の値（例: `Ubuntu`, `Ubuntu-22.04`）を設定に入力してください。

### 設定が保存されない / リセットされる

設定は `DockerManager.exe` と同じフォルダの `settings.json` に保存されます。
実行ファイルのあるフォルダへの書き込み権限があるか確認してください。
