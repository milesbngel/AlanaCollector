# Windows 桌宠形象制作交接

沿用 Alana 的流程时，先用 GPT-Image 生成一张透明的 4 × 4 精灵图，再从同一张图导出 WPF 播放资源、动画 GIF 和 Windows 图标。新形象只需按下方的帧顺序设计动作，就能复用现有的投喂动画。

![Alana 鲸鱼从闭嘴到张嘴，再吞咽并回到闭嘴的动画](../Alana/Assets/whale-eating.gif)

## 生成原图

先确定角色、朝向、配色和进食动作。Alana 用的是朝右的圆润蓝色像素鲸鱼。鲸鱼的眼睛、尾巴和身体位置固定，嘴部与下颌逐帧变化。如果新角色用舱门或其他部位接收文件，可以把张嘴和吞咽换成相应动作。

用内置 GPT-Image 生成**一张透明背景的方形 RGBA PNG**。画面为四列四行，按从左到右、从上到下排列，一格一帧。每格应有足够透明留白，外框留在格内，身体的参照点和比例保持稳定。检查格线、文字和棋盘格是否混入成品。下面是可复用的英文提示词。把方括号内的内容改成新角色的设定即可。 [鲸鱼原始提示词](../README.md#鲸鱼素材)

```text
Create one square transparent RGBA pixel-art sprite sheet for an original Windows desktop pet.
The character is [CHARACTER AND DISTINCTIVE FEATURES], facing [DIRECTION], in [PIXEL STYLE AND PALETTE].
Arrange exactly 16 poses in 4 equal square columns and 4 equal square rows, in row-major reading order.
Keep the body position, scale, and silhouette registration consistent across cells. Animate only [FEEDING MOTION].
Frame 1 is the closed idle pose. Frames 2–7 gradually open. Frame 8 is the widest opening and must work as a held pose.
Frames 9–12 show the character taking a bite and closing gradually. Frames 13–16 finish the swallow and return to a closed pose.
Keep every complete sprite inside its cell with clear transparent padding. Use distinct poses for adjacent frames.
Use real alpha transparency. Omit grid lines, text, labels, scenery, shadows, and extra objects.
```

## 帧顺序和交互

| 帧号 | 图像动作 | 应用如何使用 |
| --- | --- | --- |
| 1 | 闭嘴待机 | 桌面默认画面，也是设置页标识和应用图标的来源 |
| 2–7 | 逐渐张嘴 | 可接收的文件进入拖放区域后播放 |
| 8 | 完全张嘴 | 文件悬停在桌宠上时保持这一帧 |
| 9–12 | 咬合并收口 | 松手投喂后继续播放 |
| 13–16 | 吞咽并回到闭嘴 | 播完后回到第 1 帧 |

拖走或按 Esc 取消时，张嘴阶段从当前帧倒放回待机。快速松手时，应用会接着播完剩余的张嘴和吞咽帧。GIF 和应用都以每帧 50 毫秒为基准，GIF 的 16 帧完整播放是 0.8 秒。 [动画实现](../Alana/WhaleAnimation.cs) · [拖放事件](../Alana/PetWindow.xaml.cs)

## 切帧和导出

在新桌宠的项目副本中复用导出脚本。沿用 Alana 的文件名时，把生成的原图保存为 `Alana/Assets/whale-sheet.png`，然后在项目根目录运行以下命令。脚本会写入表中的三个导出文件。 [导出脚本](../tools/build_whale.py)

```powershell
py -3.12 -m pip install Pillow
py -3.12 tools/build_whale.py
```

脚本按原图尺寸的四等分边界取格，所以也能处理 Alana 的 1254 × 1254 原图。它将 alpha 小于 128 的像素设为全透明，其余像素设为不透明。随后用 16 帧的合并包围盒加 4 像素留白，为每帧做同一尺寸、同一偏移的裁切。统一裁切保留各帧之间的相对位置。

| 文件 | Alana 样例 | 用途 |
| --- | --- | --- |
| [whale-sheet.png](../Alana/Assets/whale-sheet.png) | 1254 × 1254，RGBA | GPT-Image 原图，供复查和重新导出 |
| [whale-frames.png](../Alana/Assets/whale-frames.png) | 996 × 724，RGBA | 统一裁切后的 4 × 4 精灵图，每帧 249 × 181，WPF 从这里读取 |
| [whale-eating.gif](../Alana/Assets/whale-eating.gif) | 16 帧，每帧 50 毫秒 | 用于预览完整的进食动作 |
| [whale.ico](../Alana/Assets/whale.ico) | 256 × 256 的图标画布 | 第 1 帧居中加透明边后导出，供 Windows 可执行文件使用 |

## 接入 WPF

- 保持导出文件名、4 × 4 网格和帧顺序时，可以直接重新构建。WPF 会将精灵图按网格切帧。设置页通过共享的 `IdleFrame` 取得第 1 帧，桌宠则以最近邻缩放显示像素图。 [动画实现](../Alana/WhaleAnimation.cs) · [设置页接入](../Alana/SettingsWindow.xaml.cs) · [桌宠窗口](../Alana/PetWindow.xaml)
- 改用新文件名时，同步更新导出脚本的文件名、项目中的 PNG 资源与 ICO 图标路径，以及动画类读取 PNG 的路径。改动帧数或时长时，同步更新导出和播放两端。 [导出脚本](../tools/build_whale.py) · [项目文件](../Alana/Alana.csproj) · [动画实现](../Alana/WhaleAnimation.cs)

## 交付前验收

1. **检查原图。** 逐格确认主体完整、留白透明、动作顺序正确。对比同一个眼睛或身体参照点，检查相邻帧是否跳动。
2. **检查导出。** 脚本会检查每格是否有主体、主体是否触边，以及 GIF 是否保留 16 帧、每帧 50 毫秒和透明左上角。若 GIF 少帧，检查相邻帧是否过于相似，必要时重新生成有明显动作变化的原图。
3. **检查桌面播放。** 启动应用，在深色和浅色窗口前检查边缘和缩放效果。用临时文件覆盖拖入后悬停、拖走或按 Esc、快速松手及正常投喂。确认待机、张嘴保持和吞咽结束都显示正确的帧，同时检查设置页标识与可执行文件图标。
4. **核对交付文件。** 保留新角色的实际生成提示词、原图、精灵图、GIF 和 ICO。运行现有检查项目后再发布 Windows x64 免安装版。 [测试代码](../Alana.Checks/Program.cs) · [构建与发布命令](../README.md#构建与验证)
