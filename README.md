# BIN · Windows 划词翻译

欢迎使用BIN，以下是使用宣传片~

https://github.com/user-attachments/assets/d809a429-79ae-4da5-9b0b-c503431ff8d7

[下载演示视频（4K）](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-Promo-4K120.mp4) · 演示使用预设译文

读英文论文或技术文档时，选中一个词或一段话，点一下 **BIN**，就能在原文旁看到中文译文。

查词时，把浮窗缩成小气泡，少遮几行正文。遇到长句，点「查看原文」对照着读，或点「重译」换一种译法。

## 快速开始

在 Windows x64 上安装 Git 和 .NET 10 SDK，打开 PowerShell 7，从源码构建并启动 BIN。

```powershell
git clone https://github.com/HB-happy-hh/BIN.git
Set-Location BIN
./build.ps1
& './dist/BIN/BIN.exe'
```

首次启动时，点击右上角的齿轮，粘贴自己的 [DeepSeek API Key](https://platform.deepseek.com/api_keys) 并点「确定」。验证通过后，选择翻译模型，点「保存设置」。

- **手动翻译**　把英文粘贴到主窗口，按 `Ctrl + Enter`。
- **桌面启动**　右键点击托盘里的 **BIN** 图标，选择「创建桌面快捷方式」。

仅选中文字不会发送请求。提交翻译后，BIN 会联网将待译文本发给 DeepSeek，**可能产生 API 费用**。「结合上下文翻译」默认关闭，开启后查词时可能附带同句中的部分文字。

[MIT 许可证](LICENSE) · 演示视频除外
