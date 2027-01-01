# Cat Cursor 黑猫版 · Windows

**原作者为 [brocketdesign](https://github.com/brocketdesign)，原项目为 [Cat Cursor](https://github.com/brocketdesign/cat-cursor)。** 这个私有仓库由 [jiuling90233](https://github.com/jiuling90233) 维护，基于上游 [`3204369`](https://github.com/brocketdesign/cat-cursor/tree/320436985a25f86e9e4518ab54f4dce4d7f83117) 的 Windows 源码继续修改。

上游实现了桌面光标、程序化骨骼、着色器和动画系统。这里保留原作者署名，仅记录个人 Windows 改动，未附加新的项目许可证。

黑猫版使用简体中文界面和单一黑猫外观。跟随、注视、点击、拖动、抚摸、滚轮拨屏和打字后的淡入都做了调整。[声音来源与处理记录](Sounds/ATTRIBUTION.md) 单独列出。

## 构建和运行

在 Windows 10 或 11 上安装带桌面开发组件的 .NET SDK 和 .NET Framework 4.8 目标包。在仓库根目录打开 PowerShell，执行以下命令。

```powershell
dotnet build .\windows\CatCursor.csproj -c Release -p:CatVerify=true
```

`CatVerify` 会使用隔离配置检查交互逻辑和离屏渲染。构建失败时，先看输出中的错误。自测报告保存在 `windows\obj\Release\net48\verify\results.txt`。只想编译时可去掉 `-p:CatVerify=true`。

```powershell
& '.\windows\bin\Release\net48\Cat Cursor.exe'
```

程序从托盘管理。如果已经有一个实例在运行，先在托盘退出旧实例，再运行新构建。仅在后台启动时可追加 `--background`。

项目会自动寻找 Windows SDK 的 `fxc.exe` 来预编译着色器。没有该工具时程序会在首次渲染时编译内嵌的 HLSL。可用 `-p:CatFxc=off` 验证这一流程。
