# Cat Cursor 黑猫版 · Windows

**原作者为 [brocketdesign](https://github.com/brocketdesign)，原项目为 [Cat Cursor](https://github.com/brocketdesign/cat-cursor)。** 本仓库由 [jiuling90233](https://github.com/jiuling90233) 维护，基于上游 [`3204369`](https://github.com/brocketdesign/cat-cursor/tree/320436985a25f86e9e4518ab54f4dce4d7f83117) 的 Windows 源码继续修改。

上游实现了桌面光标、程序化骨骼、着色器和动画系统。这里保留原作者署名，仅记录个人 Windows 改动，未附加新的项目许可证。

![黑猫停步注视、用右前爪拨屏、按住光标圆点的程序实绘](docs/preview.png)

## 改了什么

- **外观和界面**　保留一只金眼黑猫，调整头身比例、胡须、眼睛和毛发光照。设置和托盘菜单使用简体中文。
- **跟随和点击**　停下时保持原朝向，鼠标从头部划到脚边时先看一眼。滚轮后就地点按时侧身挪一小步，前爪对准圆点。按住慢拖时由双爪接手。
- **屏幕边缘**　猫在上沿和两侧给身体留出空间，允许耳朵或尾巴越界。鼠标靠近上沿时，可以抬爪够到高处。相邻显示器的接缝允许通行。
- **滚轮和抚摸**　猫坐着朝屏幕左后方抬起右爪，上滚向下拨，下滚往上推，收爪后继续坐着。抚摸时交替眯眼、抬下巴和轻蹭。
- **打字和桌面**　打字隐藏后通常淡入，偶尔从侧面跳回来。修复桌面框选时误隐藏，减少菜单缩放时的重复分配。
- **待机和唤醒**　淡出结束后隐藏透明窗口。绘制停顿约一秒时先撤掉旧画面，恢复后再显示猫咪。熄屏和唤醒时也会处理窗口，避免留下黑框。
- **头部特效**　系统忙碌时猫继续原来的动作，额头不再显示加载圆圈。用力晃动鼠标让猫转晕摔倒后，五颗星星会绕着脑袋转。

[改动记录和复查方法](docs/CHANGES.md) · [动作录音与署名](Sounds/ATTRIBUTION.md)

仓库只保存 Windows 源码、构建资源和说明。喵声沿用上游 `voice-cat.wav`。本机自用的替代录音、个人配置、安装包及原工作区提交历史均未上传。

## 构建和运行

在 Windows 10 或 11 上安装 .NET SDK 和 .NET Framework 4.8 开发人员包。在仓库根目录打开 PowerShell，执行以下命令。

```powershell
dotnet build .\windows\CatCursor.csproj -c Release -p:CatVerify=true
```

`CatVerify` 会使用隔离配置检查交互逻辑和离屏渲染。构建失败时，先看输出中的错误。自测报告保存在 `windows\obj\Release\net48\verify\results.txt`。只想编译时可去掉 `-p:CatVerify=true`。

```powershell
& '.\windows\bin\Release\net48\Cat Cursor.exe'
```

程序从托盘管理。如果已经有一个实例在运行，先在托盘退出旧实例，再运行新构建。仅在后台启动时可追加 `--background`。

项目会自动寻找 Windows SDK 的 `fxc.exe` 来预编译着色器。没有该工具时程序会在首次渲染时编译内嵌的 HLSL。可用 `-p:CatFxc=off` 验证这一流程。
