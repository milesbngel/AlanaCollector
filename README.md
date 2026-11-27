# Alana · Windows 鲸鱼桌宠

双击 Windows x64 免安装版 `dist/Alana.exe`，在首次设置中选择工作目录。把资源管理器里的文件拖到小鲸鱼身上，松手时按扩展名移动到对应子目录。

- **左键拖动**移动桌宠。松手时靠近屏幕工作区边缘会吸附。
- **双击**打开工作目录。**右键**打开设置、切换置顶、查看上次移动结果或退出。
- 点设置页右上角的 **？** 可阅读内置使用帮助。
- 设置页左侧可新建或选择分组。在右侧选择常用扩展名或输入自定义扩展名，再点 **＋ 添加**。点扩展名标签上的 **×** 可移除。
- 所有分组（包括「其他」）默认按投喂当天的 Windows 本地日期归档，例如 `Office/20260101/test.ppt`。旧版分组会在升级时开启按日归档，之后可在各分组中取消勾选。
- 同名文件由 Windows 自动改名，保留目标目录中的原文件。文件夹和已经在目标分组中的文件会跳过。

配置保存在当前用户的 `%LOCALAPPDATA%\Alana\settings.json`。分组变更应用于之后的投喂。

## 构建与验证

使用 Windows x64 和 .NET 10 SDK，在项目根目录运行以下命令。也可以用本工作区的 `.artifacts/dotnet/dotnet.exe` 替换 `dotnet`。

```powershell
dotnet run --project .\Alana.Checks\Alana.Checks.csproj -c Release
dotnet publish .\Alana\Alana.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist
```

验证程序使用临时文件检查实际的 Windows Shell 移动、同名保留、占用与无权限故障、WPF 拖放事件与动画、四角吸附、置顶和配置持久化。如果临时目录和项目在不同磁盘上，也会执行跨盘测试。发布产物包含 .NET 运行时。

### 实测范围

- Windows 11 25H2 x64 实测了免安装版启动、首次设置、鼠标跨屏拖动和吸附、双击打开目录，以及 Windows Shell 跨盘移动。
- 投喂通过 WPF 拖放事件和真实 Shell 移动联测。桌面自动化工具限制从资源管理器拖到另一个窗口，实体鼠标投喂未单独验证。
- Windows 10 22H2 x64 做了 Win32 API 版本核对。该版本的实机启动、混合 DPI 显示器组合和显示器断开场景仍待实测。 [Windows DPI API](https://learn.microsoft.com/windows/win32/hidpi/dpi-awareness-context) · [.NET 支持的 Windows 版本](https://learn.microsoft.com/en-us/dotnet/core/install/windows)

## 鲸鱼素材

- 制作新形象时，参考 [Windows 桌宠形象制作交接](docs/desktop-pet-handoff.md)。
- `Alana/Assets/whale-sheet.png` 是内置 GPT-Image 生成的透明 4 × 4 原始精灵图。
- `Alana/Assets/whale-eating.gif` 是同一组 16 帧导出的透明 GIF，每帧 50 毫秒。
- 应用读取由原图统一裁切的 `whale-frames.png`。如需重新导出，安装 Pillow 后运行 `python tools/build_whale.py`。

<details>
<summary>GPT-Image 生成提示词</summary>

Use case: game assets. Create ONE square transparent RGBA pixel-art sprite sheet for a cute big blue whale Windows desktop pet. Exactly 4 columns by 4 rows = 16 equal square cells, no separators or grid marks, read row-major. Each cell contains the same adorable round whale, facing RIGHT in side profile, tiny eye, chunky cyan flipper, pale blue belly, raised small tail at left. The whale repeats at EXACTLY the same horizontal/vertical registration and scale in all 16 cells, generous transparent room around it and ample distance between rows/columns. Occupy ~76% of each cell width and ~55% height. Dark navy crisply stepped single-pixel-style silhouette, limited flat blue palette, appealing 16-bit pixel aesthetic at small sizes, clean transparent background with no scenery, shadows, motion lines, bubbles, lettering, numbers, or other objects. Animate only the mouth and slight jaw/belly movement. Row 1 frames 1–4 mouth closed then gradually opening a little, row 2 frames 5–8 opens more until frame 8 has a clearly wide dark open mouth, row 3 frames 9–12 mouth closes in visibly graded phases like taking a bite, row 4 frames 13–16 closes and gives a very subtle satisfied cheek/puff, ends gently closed. Keep face identity, eye, tail and whale anchor fixed. Clean game-ready sprites; every one of exactly sixteen separated whales must fit in its own equal grid cell without cropping or touching the cell borders. No outside markings. Actual transparent alpha, no checkerboard drawn in the image.

</details>
