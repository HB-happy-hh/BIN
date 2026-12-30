# BIN

欢迎使用BIN，以下是使用宣传片~

https://github.com/user-attachments/assets/d809a429-79ae-4da5-9b0b-c503431ff8d7

[下载演示视频（4K）](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-Promo-4K120.mp4)

## 快速开始

**[下载 BIN · Windows x64](https://github.com/HB-happy-hh/BIN/releases/latest/download/BIN-win-x64.exe)**　[查看版本说明](https://github.com/HB-happy-hh/BIN/releases/latest)　[使用说明](docs/使用说明.txt)

将 `BIN-win-x64.exe` 放在自己有写入权限的固定文件夹中，双击运行。使用 0.7.0 以前版本的用户请先从托盘退出旧版，再手动升级一次。已保存的密钥和偏好会继续沿用。

点击右上角的齿轮，在「翻译引擎」中选择一种服务。

- **Codex**　安装 Windows 官方 Codex 桌面版或独立的 [Codex CLI](https://learn.chatgpt.com/docs/codex/cli)，依次确认连接和额度提示，按需在浏览器中登录 ChatGPT。翻译会消耗 Codex 额度，无需打开桌面客户端。
- **DeepSeek**　粘贴自己的 [DeepSeek API Key](https://platform.deepseek.com/api_keys)，点击「验证」。翻译按 DeepSeek API 计费。

选择翻译模型和思考强度，点击「保存设置」。在浮窗切换引擎、模型或思考强度会保留原译文，点击「重译」才会重新发送原文。

当桌面版内置 CLI 和标准 npm 安装同时存在时，BIN 优先使用版本较新的 CLI。更新 Codex 后，可在「设置 → 翻译模型」菜单末尾点击「刷新模型」，重新检测 CLI 和当前账号的可用模型。BIN 会保留已选模型。如需使用 GPT-6.3-Astra，请在列表中选中它并保存，具体可选项取决于账号和客户端。

右键点击托盘里的 **BIN** 图标，可创建桌面快捷方式。

## 软件更新

从 0.7.0 起，发布版启动后会静默检查 GitHub 正式版，保持运行时每天检查一次。也可以右键托盘图标，选择「检查更新」。

使用 0.7.0 的用户可从托盘菜单检查更新，在原更新窗口点击「立即更新」升级。

从 0.7.1 起，主窗口右上角的设置齿轮出现红点时，打开设置，在「软件更新」一行点击「更新至…」即可下载。进度和「取消」按钮会显示在同一行。关闭设置后会继续下载，重新打开即可查看进度。

BIN 会核对版本、文件大小与 SHA-256，运行离线自检，再等当前翻译、编辑或设置完成后切换。程序路径、已保存的配置、当前原文和译文会保留。如果新版无法接手，BIN 会尝试恢复原文件。检查和下载只访问 GitHub 发布信息与文件，不携带翻译内容或密钥。

## 从源码构建

安装 Git 和 .NET 10 SDK，在 Windows x64 的 PowerShell 7 中运行以下命令。

```powershell
git clone https://github.com/HB-happy-hh/BIN.git
Set-Location BIN
./build.ps1
& './dist/BIN/BIN.exe'
```

维护者发布新版时，先修改 `src/QuickTranslate/QuickTranslate.csproj` 的三段版本号，再执行 `.\package-release.ps1`。将 `artifacts/releases/vX.Y.Z` 下的 `BIN-win-x64.exe` 和 `BIN-update.json` 一起上传至对应标签的 GitHub 正式版并设为最新。检查更新优先读取 GitHub API，遇到限流或网络故障时使用随包清单。普通代码推送不会触发更新。

欢迎大家提交PR ，issue，持续改进项目~


[MIT 许可证](LICENSE) · 服务图标归各自权利人所有。
