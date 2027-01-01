# Windows 黑猫版改动记录

原项目由 [brocketdesign](https://github.com/brocketdesign/cat-cursor) 开发。仓库首个提交摘录上游 [3204369](https://github.com/brocketdesign/cat-cursor/tree/320436985a25f86e9e4518ab54f4dce4d7f83117) 中的 Windows 程序、简体中文资源和音效，作为比较基线。后续改动由 jiuling90233 整理。

## 移除忙碌等待，保留摔倒星星

- Windows 的忙碌光标不再触发等待姿势，猫可以接着跟随、坐着或接受抚摸。设置里的“等待”预览也已移除。
- 删除额头旋转白点的着色器代码。恢复转晕摔倒时头顶环绕的五颗星星，保留拍爪标记、睡眠提示和摸猫反馈。
- 在设置里依次预览坐下、转晕摔倒和点击。普通坐姿的额头没有白圈，摔倒约 0.8 秒后会出现星星，落爪仍有点击标记。滚轮停下后猫应继续面向原来的方向坐着。

## 滚轮后点按和屏幕边缘

### 点击时只转一小段

滚轮结束后，身体仍面向屏幕左后方，但追赶方向可能刚好相反。以往点击时直接恢复追赶朝向，抬爪期间就可能转过近半圈。把身体方向完全锁住，又需要横挪一大步。

现在 [Follower.cs](../windows/Follower.cs) 在落爪前选择站位。转角超过 72° 时，在当前可见朝向的左右各 72° 内比较转身和挪步的代价，允许前腿弯曲补足剩余距离。松手后保留站位。这个限制只处理从拨屏姿势就地点按的过渡，正常追赶仍允许掉头。

### 到边缘留出身体的位置

[Overlay.cs](../windows/Overlay.cs) 将显示器边界换算成鼠标使用的逻辑坐标，按鼠标所在的高度或宽度检查相邻屏幕。[Placement.cs](../windows/Placement.cs) 约束脚下位置。上沿多留一些空间，两侧可以露出半个身子，耳朵和尾巴仍可越界。

点按和拖动优先对齐落点。[Rig.cs](../windows/Rig.cs) 根据当前肩部位置和爪尖目标解出腕部深度，限制前腿的伸展。[Pose.cs](../windows/Pose.cs) 让猫抬爪时略微偏头。慢拖经过边缘时，普通落爪与抬爪之间平滑切换。

### 回放结果

下表来自相同鼠标轨迹的离屏回放。像素均为逻辑像素。可见比例按透明度不低于 128/255 的像素计算，比较裁切前后数量。

| 操作 | 改动前 | 改动后 |
|---|---:|---:|
| 向右下追赶，滚一格，坐稳后原地点按，120 Hz 样例的最大转角 | 173.3° | 72.0° |
| 距上沿 16 px，8 种来向 × 3 种静止姿态的最小可见比例 | 0.5% | 79.3% |
| 位于四角，8 种来向 × 3 种静止姿态的最小可见比例 | 0% | 70.2% |

以上比例只描述静止样本。点击极端角落时，身体会稍微靠出屏幕以便落爪。四边和四角的 6,912 组点按与 2,304 组拖动中，稳定接触期内爪尖或双爪中点到光标的最大投影误差低于 0.001 px。快速甩动和抬爪过程允许跟随延迟。错位多屏使用模拟布局验证，实机跨屏和主观手感仍需桌面观察。

## 之前的黑猫版改动

| 部分 | 改动与入口 |
|---|---|
| 外观 | [Style.cs](../windows/Style.cs)、[Rig.cs](../windows/Rig.cs)、[cat.hlsl](../windows/cat.hlsl) 调整体型、毛发、瞳孔和胡须，保留程序化渲染。 |
| 交互 | [Follower.cs](../windows/Follower.cs)、[Pose.cs](../windows/Pose.cs) 处理追赶、低头注视、拖动、摸猫和独立的右爪拨屏。 |
| 桌面 | [Native.cs](../windows/Native.cs)、[Overlay.cs](../windows/Overlay.cs) 区分桌面框选和全屏程序，控制打字淡入与偶尔的侧跳，分离音量查询和绘制。 |
| 渲染 | [Renderer.cs](../windows/Renderer.cs) 复用画布、纹理和图元。项目文件支持可选的着色器预编译。 |
| 中文和音效 | [中文资源](../Languages/zh-Hans.json)、[Studio.cs](../windows/Studio.cs) 调整设置和菜单。五项动作录音见[来源与处理记录](../Sounds/ATTRIBUTION.md)。 |

## 如何复查

先按 [README](../README.md) 构建。`CatVerify` 自动运行 [SelfTest.cs](../windows/SelfTest.cs) 中的脚本输入与离屏检测。需要单独复查时，在仓库根目录运行下面的 PowerShell 命令。

```powershell
$exe = (Resolve-Path '.\windows\bin\Release\net48\Cat Cursor.exe').Path
$log = Join-Path $env:TEMP 'cat-cursor-logic.txt'
& $exe --logictest $log --render | Out-Null
if ($LASTEXITCODE -ne 0) { Get-Content $log | Select-String '^FAIL' }
```

本轮自测包含拨屏后从八个方向进入的左、右、中键点击，负屏幕坐标，150% 缩放，部分相接的双屏，四角斜向慢拖和角落实际绘制比例。独立的大批量回放用于本次测量，未包含在上述命令中。

手动复查时可先向右下移动鼠标，滚动后等猫坐稳，原地按住左键再沿上边缘慢拖。观察猫是否能收住转身、松手后自然收爪。若使用多屏，再依次经过屏幕相接处和高低不齐处。
