# InModifiedYear · PICO 随机生态盒

目标为 PICO Space Pro 的 PICO OS 6 共享空间。开发包包含 ARM64 和 x86-64 运行库，最低 Android API 35。应用 ID 为 `com.inmodifiedyear.pico`。APK 使用 Android 调试密钥签名。

## 观察与操作

打开应用会生成一盒新地貌，顶部显示六位种子、地貌、气候和生长阶段。点「换一盒」更换种子，点「重置」恢复同一盒的初始状态和观看角度。拖动木托盘可以旋转或调整俯仰角。

点尺度按钮在 250 m、500 m、1 km 之间循环。改变的是以盒心为原点的观察范围，托盘的物理大小保持不变。切换尺度保留种子和生长阶段。上次成功显示的尺度会保存在本机，旧版 2 km 和 4 km 设置会回落到 1 km。

每经过 32 秒，生态由萌发进入生长，再进入繁盛。点「暂停」可同时暂停演替、飞鸟和云。生成期间可继续观察上一盒，新模型加载失败时会保留原来的画面。空间版只提供随机生态盒。五个演示关卡、教程、目标和操作道具均未打包。最初的场景和资源可以从 Git 历史恢复。

## 构建与安装

在工作树根目录使用 Windows PowerShell 5.1。需要 Godot 4.7.1 .NET、.NET 8 或更高版本 SDK、JDK 17、Android SDK Platform 36、Build-Tools 35.0.0、Platform-Tools 和中文字体。首次解析 Gradle 依赖需要联网。

```powershell
.\PicoSpatial\Build.ps1
```

可通过参数 `-Godot`、`-JavaHome`、`-AndroidSdk` 或环境变量 `GODOT4_MONO`、`JAVA_HOME`、`ANDROID_HOME` 指定路径。脚本还会读取本地 `PicoSpatial/build/toolchain.json` 中的同名参数。物种资源和烘焙代码均未变动时可用 `-SkipBake`。日志在 `PicoSpatial/build/logs/`。

构建完成后在已开启调试的 PICO 设备上安装。若有多台设备，请为 adb 指定序列号。

```powershell
adb devices -l
adb install -r .\Export\InModifiedYear-PICO.apk
adb shell am start -W -n com.inmodifiedyear.pico/dev.godot.picospatial.LaunchActivity
```

## 画面和性能验证

在 Godot 中打开本目录的 `project.godot` 可预览。N 换一盒，R 重置，S 或滚轮改变尺度，空格暂停，A 和 D 旋转。也可用鼠标拖动和点击。桌面预览使用 Forward+，匹配主工程的正午光色和色调映射。模型顶点颜色以线性 RGB 保存，使用兼容渲染器直接预览会使中间调偏暗。

- `Ecobox/MasterHeight.gd` 移植了 PC 版 `sim_master.glsl` 中随机生态盒的地形公式。`Climate.gd` 按 `GameBootstrap.Roll` 的顺序复现种子的气候参数。同步修改这些算法时请更新 `tools/TestRuntime.gd` 中的对照点。
- `../Scripts/PicoBake/` 从主工程烘焙物种和伴生植物的模型。头显运行时采样 193 × 193 的地形网格，额外细分海岸，按坡度、温度、水深和湿度布置动植物。每次演替复用已有地形，仅重算生态分布和接触阴影。
- `tools/Compose.gd` 使用空间插件导出启动模型和操作面板。`Diorama.gd` 在后台生成新生态盒。`LandscapeGlb.gd` 将地表、剖面和生物写成一个 GLB。Android 端通过只读文件映射加载并替换模型。常规帧只检查旋转节点、鸟和云，面板按显隐变化同步。
- 构建会运行 JVM 单测，校验 APK 签名、16 KiB 对齐和模型引用，再从成品中提取运行包和场景清单，在隔离目录下用模拟桥测试种子、尺度、演替、重置、交互和加载失败回退。

头显画面由 PICO 原生空间渲染器呈现。桌面预览不能验证头显光照、手势命中、实际帧率或内存峰值。当前用顶点颜色表现水深、水纹和岩层，用三个阶段表现生态演替。PC 的连续水文模拟、实时水面折射、体积天气、昼夜循环和完整生态求解尚未移植。

基于 [Daachun/godot-spatial-plugin 37bf74c](https://github.com/Daachun/godot-spatial-plugin/tree/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed)，使用 PICO Spatial SDK 6.3.4 和 Godot Android 4.7.1。本分支扩展了插件的场景同步和运行时模型替换。详见[上游兼容性说明](https://github.com/Daachun/godot-spatial-plugin/blob/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed/docs/compatibility.md)。
