# BIN

**在 Windows 上划选英文，点击 BIN，在原文旁边看中文译文。**

读到长句时，展开浮窗对照原文；想继续往下读时，切到迷你模式。需要编辑或重新翻译时，可以放大到主窗口。三种模式共享同一次翻译进度。

https://github.com/user-attachments/assets/8e010bd6-c54f-4ce0-b567-e3ae3199798c

**《关于相遇》** · 18.5 秒 · [下载 4K 120 fps](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-4K120.mp4) · [下载 1440p 120 fps](https://github.com/HB-happy-hh/BIN/releases/download/v0.5.1/BIN-1440p120.mp4)

演示使用预设译文。实际翻译需要联网和自己的 [DeepSeek API Key](https://platform.deepseek.com/api_keys)，请求可能产生费用。仅划选文字不会发送翻译请求。

## 快速开始

在 Windows x64 上安装 PowerShell 7 和 .NET 10 SDK，然后在 PowerShell 里运行以下命令。

```powershell
git clone https://github.com/HB-happy-hh/BIN.git
Set-Location BIN
./build.ps1
& './dist/BIN/BIN.exe'
```

构建完成后，双击 `dist/BIN/BIN.exe` 也可以启动。无需下载本地翻译模型。

### 创建桌面快捷方式

启动 `BIN.exe` 后，右键单击任务栏通知区域的 **BIN** 图标，选择 **创建桌面快捷方式**。以后双击桌面上的 **BIN** 即可启动。

如果桌面已有同名快捷方式，BIN 会保留它。从旧版升级或移动程序后，请在快捷方式的「属性」里把「目标」改为新版 `BIN.exe` 的完整路径。

## 首次使用

1. 启动 BIN 后，点击主窗口右上角的齿轮打开「设置」。也可从托盘右键菜单进入。首次使用时，输入英文后点击「翻译」也会打开设置。
2. 此时「翻译模型」显示「未选择」，「思考强度」显示「关闭」，两项均为灰色。在设置顶部的 API Key 区域点击「获取 API Key」，前往[官方密钥管理页](https://platform.deepseek.com/api_keys)。粘贴密钥后，点击输入框旁的「确定」或按回车。BIN 只请求模型列表，验证通过后立即保存密钥。验证失败时，输入框下方会显示原因。
3. API Key 旁显示「已配置」后，打开「翻译模型」下拉菜单，选择可用模型，再按需调整思考强度，点击底部的「保存设置」。列表为空时，点菜单末尾的「刷新模型」。
4. 在网页或文档中选中英文，点击选区旁的 BIN 图标。也可在主窗口粘贴英文，按 **Ctrl + Enter** 翻译。

如果旧版使用的是本机模型，升级后请先选择 DeepSeek 模型。没有保存密钥时，先完成密钥配置。升级或保存密钥不会自动发送之前选中的文字。

## 主窗口、浮窗和迷你模式

三种界面一次只显示一个。切换界面时，正在进行的翻译会继续，不会重复请求。鼠标停在浮窗右上角的两个折角图标上，会显示对应的操作提示。

| 操作 | 效果 |
| --- | --- |
| 点击选区旁的 BIN 图标 | 选区通过复核后，主窗口隐藏，置顶浮窗显示新译文。仅选中文字不会切换窗口。 |
| 点击向内收拢的图标（切换到迷你模式） | 划词译文会回到原选区下方，尖角指向原文。空间不足时自动换边。点击向外的双箭头恢复完整浮窗。 |
| 点击向外展开的图标（放大到主界面） | 切换到主窗口，保留原文、译文和本次重译结果。点击左上角的 **BIN** 或托盘图标也可切换。 |
| 点击主窗口英语区或简体中文区右下角的复制图标 | 复制对应区域的全文。译文完成后才能复制，复制成功时图标短暂变为对勾。 |
| 上下拖动主窗口中间的分隔线 | 向下拖可多看几行英文，向上拖可多看几行译文。窗口大小不变。 |
| 点击主窗口标题栏上最小化左侧的图标（回到浮窗） | 切回完整浮窗。正在生成的译文会继续显示，尚未提交的原文需点击「翻译」才会发送。 |
| 在迷你模式拖选译文，按 **Ctrl+C** | 仅复制选中的文字。点击复制图标仍会复制完整译文。 |
| 拖动完整浮窗顶部空白处，或迷你模式复制按钮左侧的空白处 | 移动窗口。拖走迷你气泡后尖角收起，展开再缩小可回到原选区。长文的操作栏固定在底部，短句的按钮在同一行右侧。 |
| 拖动完整浮窗或迷你浮窗的边缘、四角 | 调整大小。向下拉可以看到更多译文。两种模式分别保留本次调整的尺寸，关闭浮窗后恢复默认。 |
| 点击「重译」 | 首次重译会请求另一种表达。有两份译文后，原文和模型设置不变时可在两份结果之间切换，无需再次请求。 |
| 按 Esc | 如有弹出菜单，先收起菜单。菜单关闭后，按 Esc 可关闭浮窗。完整浮窗也可点击 × 关闭。 |

关闭主窗口后，BIN 仍在通知区域运行。右键托盘图标可暂停划词、重启或退出。选择「重启 BIN」会中止当前翻译并清空本次原文和译文，保留已保存的设置和划词暂停状态。更多操作见[使用说明](docs/使用说明.txt)。

## 选择模型和思考强度

点击主窗口的齿轮打开「设置」，再次点击齿轮即可收起。从「翻译模型」下拉菜单选好可用模型后，在「思考强度」一行直接点选 **关闭、轻度、深度、最高** 中的一档，再点击底部的「保存设置」。直接收起设置与点击 × 一样，会放弃未保存的更改，已验证并保存的密钥不受影响。浮窗中点击「模型」可打开独立卡片，选择模型和思考强度。

思考强度默认关闭，BIN 会分别记住每个模型上次选择的档位。旧版已开启「深度思考」的模型升级后使用「深度」。

**在浮窗中改用其他模型或思考强度会立即重译，可能计费。** 打开菜单或点选当前项不会发起新请求。在主窗口调整时，输入内容保留，需手动提交才会翻译。

## 数据与费用

DeepSeek 会收到你提交的选区或手动输入的英文。「结合上下文翻译」默认关闭。开启后，符合条件的短词翻译会附带同句参考文字。请勿提交不适合发送给外部服务的内容。

首译、首次重译、手动重试和浮窗触发的新翻译都可能计费。详见[官方价格](https://api-docs.deepseek.com/zh-cn/quick_start/pricing/)和[开放平台隐私政策](https://cdn.deepseek.com/policies/zh-CN/deepseek-open-platform-privacy-policy.html)。

密钥经当前 Windows 账户加密后保存在本机。设置页顶部设有独立的 API Key 区域。灰色「已配置」表示 BIN 能读取本机密钥。未配置或读取失败时会显示输入框，只有首次配置时才显示「获取 API Key」链接。

要更换密钥，点击「已配置」旁的铅笔图标，在输入框中粘贴新密钥，点击输入框旁的「确定」或按回车。验证成功后，BIN 立即替换原密钥并关闭「结合上下文翻译」。设置窗口保持打开，点「保存设置」可保存其他更改。验证完成前点「取消」或按 Esc，原密钥会保留。验证失败时，原密钥不变，输入框下方会显示原因。如需撤销平台密钥，请前往[官方密钥管理页](https://platform.deepseek.com/api_keys)。

## 本地界面热重载

在项目根目录的 `.tools` 文件夹下创建空文件 `bin-live.enabled`，再启动 `dist/BIN/BIN.exe`。无需安装 Visual Studio。要关闭此功能，移走标记文件并重新启动 BIN。单独复制出去的发布包默认不开启监听。

保存 `src/QuickTranslate` 中的界面文件后，BIN 等待约 160 毫秒再更新现有控件，保留窗口、输入选区和翻译进度。可以在 `Overlay.xaml` 调整 `MiniGlyph` 的折角间距或 `ViewGlyph` 的线宽，在 `Home.xaml` 调整主窗口间距，在 `App.xaml` 修改主题颜色。新打开的设置窗也会读取 `DeepSeekSettings.xaml` 的最新外观。

热重载支持现有控件的常用尺寸、边距、颜色、字号、图形路径和简单样式值。BIN 只读取允许的外观属性。文件尚未写完或结构不匹配时继续使用上次可用的界面。

增删控件、改动模板、事件、C# 或程序图标时，运行项目根目录的 `.\build.ps1` 即可，BIN 可以保持打开。脚本在独立目录中构建并离线自检，成功后才替换发布文件并通知 BIN。同一个版本不会重复切换。保存 C# 文件本身不会触发编译。对外发布前也应运行此脚本打包界面改动。

本机运行的 BIN 会在空闲时自动启动新版并交接窗口，切换时窗口可能短暂重绘。正在翻译、拖动、输入、修改设置或验证密钥时会等待。未确认的设置请照常确认或取消。原文、译文和重译缓存通过父子进程的匿名管道传递，交接时不写入磁盘，不会自动翻译。新版仍从当前 Windows 账户读取已保存的密钥。交接期间继续编辑会推迟切换。

构建输出的 BuildId 与 `.tools/bin-live.release` 对应。运行中的本地版在恢复窗口后把自身 BuildId 写入 `.tools/bin-live.active`。若程序未运行，下次正常启动即可使用新版。手动点击托盘的「重启 BIN」仍会清空本次内容。

## 构建与测试

在 Windows x64 环境中使用 PowerShell 7 和 .NET 10 SDK，在项目根目录执行以下命令。构建脚本优先使用项目内的 `.tools/dotnet`，也可以使用系统安装的 SDK。

```powershell
./build.ps1
$check = Start-Process -FilePath './dist/BIN/BIN.exe' -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
$check.ExitCode
```

发布版离线自检不使用真实密钥，也不发送用户文字。退出码 0 表示自检通过。运行以下测试可检查选区读取、翻译请求、密钥管理、模型切换和界面行为。

```powershell
$sdk = 'dotnet'
if (Test-Path -LiteralPath './.tools/dotnet/dotnet.exe') {
    $env:DOTNET_ROOT = (Resolve-Path './.tools/dotnet').Path
    $sdk = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
}
foreach ($suite in 'SelectionTests', 'ChromeRegression', 'KeyStoreTests', 'DeepSeekTests', 'CloudRoutingTests', 'GlossaryTests') {
    & $sdk run --project "tests/$suite" -c Release
    if ($LASTEXITCODE -ne 0) { throw "$suite 测试失败" }
}
& $sdk run --project tests/UiTests -c Release -- --native-menus
if ($LASTEXITCODE -ne 0) { throw "界面测试失败" }
& $sdk build tests/DragTests -c Release
```

界面测试会将预览图写入 `artifacts/modes`，并检查主窗口缩放时的长文排版。`--native-menus` 还会用透明窗口检查菜单位置、两种浮窗的八方向连续缩放和模式切换，不操作鼠标。仅做离屏渲染时可省略该参数。

拖动测试另需 Python 3.12 和 pywin32。构建后运行 `py -3.12 tests/DragTests/run.py`。接口测试使用模拟响应，不能确认真实账户权限、余额或付费翻译效果。详见[翻译与测试说明](docs/翻译模式与测试.md)。

## 源码与资料

- [App.xaml.cs](src/QuickTranslate/App.xaml.cs) 管理生命周期、划词和窗口状态。[Selection](src/QuickTranslate/Selection) 负责读取并复核选区。
- [Cloud](src/QuickTranslate/Cloud) 负责密钥、模型列表及流式翻译。[TranslationSession.cs](src/QuickTranslate/Language/TranslationSession.cs) 管理当前译文和重译缓存。
- [Overlay.xaml](src/QuickTranslate/Overlay.xaml) 和 [Home.xaml](src/QuickTranslate/Home.xaml) 分别定义浮窗与主窗口。可用[示例页面](tests/Fixtures/selection.html)试划英文，点击翻译会使用已配置的 API。

## 许可证

BIN 源码及随附文档采用 [MIT 许可证](LICENSE)。允许商用、修改和闭源分发，分发时请保留版权和许可声明。

演示动图和宣传片不包含在上述软件许可范围内。第三方组件及素材适用各自的许可条件。项目附有 [.NET 许可](docs/licenses/dotnet.txt)和[第三方声明](docs/licenses/dotnet-third-party.txt)。
