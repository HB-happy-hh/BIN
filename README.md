# BIN

Windows 英译中划词工具。选中英文，点击 **BIN**，译文就出现在原文旁。

用**迷你模式**继续阅读，展开**浮窗**对照原文，切到**主窗口**编辑或重译。

https://github.com/user-attachments/assets/d809a429-79ae-4da5-9b0b-c503431ff8d7

[下载宣传片 · 4K 120 fps](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-Promo-4K120.mp4) · 18.5 秒 · 演示使用预设译文

## 快速开始

在 Windows x64 上安装 Git、PowerShell 7 和 .NET 10 SDK，然后在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/HB-happy-hh/BIN.git
Set-Location BIN
./build.ps1
& './dist/BIN/BIN.exe'
```

首次使用时，在「设置」里填入 [DeepSeek API Key](https://platform.deepseek.com/api_keys)，选择模型并保存。翻译会将所选内容发送给 DeepSeek，可能产生费用。

右键托盘里的 **BIN** 图标，选择「创建桌面快捷方式」，以后双击桌面图标即可启动。

[使用说明](docs/使用说明.txt) · [开发与测试](docs/翻译模式与测试.md) · [MIT 许可证](LICENSE)（不含宣传片）
