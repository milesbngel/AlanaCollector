# Alana · Windows 鲸鱼桌宠

双击 Windows x64 免安装版 `dist/Alana.exe`，在首次设置中选择工作目录。把资源管理器里的文件拖到小鲸鱼身上，松手时按扩展名移动到对应子目录。

- **左键拖动**移动桌宠。松手时靠近屏幕工作区边缘会吸附。
- **双击**打开首页。点击最近收纳的文件即可用默认应用打开，也可点击 **打开工作目录** 浏览全部文件。
- 点最近收纳条目旁的星标即可收藏。在 **收藏** 标签页可打开或取消收藏，收藏记录会保存在本机。
- 在 **归档浏览** 逐级进入工作目录的文件夹，点击路径或「上一级」返回，点击文件用 Windows 默认应用打开。
- 在 **最近收纳** 或 **归档浏览** 右键文件可直接添加标签。在 **归档浏览** 右键文件夹可向这一层的文件批量追加标签。
- 在 **最近收纳**、**收藏** 或 **归档浏览** 中右键文件，选 **详情…** 可查看路径和收纳时间，并增减标签。
- 在 **设置 → 文件标签** 为工作目录内的文件添加多个标签。在首页的 **标签检索** 输入标签的一部分，例如 `test` 可匹配 `test1` 和 `test2`，清空搜索会显示当前工作目录的全部已打标文件。
- 开启 **设置 → 投喂后创建文件标签** 后，每批投喂成功时可在弹窗的下拉框复用当前工作目录的已有标签，也可直接输入新标签。此选项默认关闭。
- **右键鲸鱼**打开设置、切换置顶、查看上次移动结果或退出。
- 点设置页右上角的 **？** 可阅读内置使用帮助。
- 设置页左侧可新建或选择分组。在右侧选择常用扩展名或输入自定义扩展名，再点 **＋ 添加**。点扩展名标签上的 **×** 可移除。
- 各分组（含「其他」）可独立选择 **按日归档**、**按月归档**或**直接入组**，默认按日。例如在 2026 年 1 月 1 日投喂，三种方式分别生成 `Office/20260101/test.ppt`、`Office/202601/test.ppt` 或 `Office/test.ppt`。
- 改变归档方式后，可重投旧文件以按本次投喂时间重新归档。已符合当前归档方式的文件重投时会跳过。
- 同名文件由 Windows 自动改名，保留目标目录中的原文件。文件夹和已经在目标分组中的文件会跳过。

配置保存在当前用户的 `%LOCALAPPDATA%\Alana\settings.json`，文件标签保存在同一目录的 `file-tags.json`。分组变更应用于之后的投喂。首页显示最近 30 个成功收纳的文件，文件详情可查看已保存的收纳时间。

## 构建与验证

在 Windows x64 上安装 .NET 10 SDK，然后在仓库根目录运行以下命令。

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
