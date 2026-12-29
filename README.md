# BIN

欢迎使用BIN，以下是使用宣传片~

https://github.com/user-attachments/assets/d809a429-79ae-4da5-9b0b-c503431ff8d7

[下载演示视频（4K）](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-Promo-4K120.mp4) ·

## 快速开始

在 Windows x64 上安装 Git 和 .NET 10 SDK，打开 PowerShell 7，从源码构建并启动 BIN，或者直接把地址丢给你的Agent安装BIN。

```powershell
git clone https://github.com/HB-happy-hh/BIN.git
Set-Location BIN
./build.ps1
& './dist/BIN/BIN.exe'
```

点击右上角的齿轮，在「翻译引擎」中选择一种服务。

- **Codex**　安装 [Codex CLI](https://learn.chatgpt.com/docs/codex/cli)，依次确认连接和额度提示，按需在浏览器中登录 ChatGPT。翻译会消耗 Codex 额度，无需打开桌面客户端。
- **DeepSeek**　粘贴自己的 [DeepSeek API Key](https://platform.deepseek.com/api_keys)，点击「验证」。翻译按 DeepSeek API 计费。

选择翻译模型和思考强度，点击「保存设置」。在浮窗切换引擎、模型或思考强度会保留原译文，点击「重译」才会重新发送原文。

右键点击托盘里的 **BIN** 图标，可创建桌面快捷方式。

欢迎大家提交PR ，issue，持续改进项目~


[MIT 许可证](LICENSE) · 服务图标归各自权利人所有。
