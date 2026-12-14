# InModifiedYear · PICO 空间沙盘

目标为 **PICO Space Pro 的 PICO OS 6 共享空间**。开发包兼容 ARM64 头显及 x86-64 PICO OS 6 模拟器，最低 Android API 35。应用 ID 为 `com.inmodifiedyear.pico`。APK 用 Android 调试密钥签名，仅用于开发测试。

## 操作

- 拖动沙盘底座可水平旋转。点击底部的「上一关」「重置」「下一关」可切换场景或重来。
- 前五关沿用桌面项目的教程顺序。把琥珀色球拖到青色圆环，或直接点球执行当前步骤。没有圆环时点球即可。
- 第六、七关供旋转观赏。随机生态盒在构建时生成，头显上重置时仍显示同一地形。
- 桌面预览时，左右方向键切换关卡，空格执行步骤，A / D 旋转，R 重置。

## 构建与安装

在工作树根目录使用 Windows PowerShell 5.1。首次构建需要 Godot 4.7.1 .NET 的 Windows 可执行文件、.NET 8 或更高版本的 SDK、支持 Vulkan 的显卡、JDK 17、Android SDK Platform 36、Build-Tools 35.0.0、Platform-Tools 和中文字体。首次解析 Gradle 依赖需要联网。

```powershell
.\PicoSpatial\Build.ps1
```

可以通过参数 `-Godot`、`-JavaHome`、`-AndroidSdk` 或环境变量 `GODOT4_MONO`、`JAVA_HOME`、`ANDROID_HOME` 指定路径。脚本也会读取本地的 `PicoSpatial/build/toolchain.json`，它包含同名的三个参数字段，路径不随 Git 提交。已经有地形数据时，加 `-SkipBake` 可跳过桌面模拟。日志写到 `PicoSpatial/build/logs/`。

输出为 `Export/InModifiedYear-PICO.apk`。连接已开启 USB 调试的目标设备后，使用 Android SDK 的 adb 安装并启动。多台设备同时在线时，请指定目标序列号。

```powershell
adb devices -l
adb install -r .\Export\InModifiedYear-PICO.apk
adb shell am start -W -n com.inmodifiedyear.pico/dev.godot.picospatial.LaunchActivity
```

## 后续开发

1. `../Scripts/PicoBake/` 在独立存档目录运行原版 C# 和 Vulkan 模拟，按七个关卡的初始状态与十二次教程操作采样地形、水体、积雪和生态。每个状态生成一份带顶点色的低多边形网格。
2. `tools/DrawLabels.ps1` 根据实际关卡数据排版中文提示。`tools/Compose.gd` 创建可在 Godot 中预览的 `Generated/Diorama.scn`，调用插件导出原生空间场景，并生成同节点路径的轻量运行场景。首次构建后即可打开本目录的 `project.godot` 预览。
3. `Diorama.gd` 通过插件桥接头显的点击、拖动和节点显隐。头显按交互切换预计算结果，完成引导即显示本关完成。桌面版的实时气候模拟、自由画笔、动态物种活动、实时目标判定及原版 HUD 没有移植。
4. 构建会运行 Android 单元测试，检查 APK 签名、对齐和模型引用，再从成品 APK 提取运行包及场景清单。独立目录中的 `tools/TestRuntime.gd` 模拟原生桥接信号，检查所有步骤。头显显示效果和实际手势仍需在目标系统上验证。

插件来源为 [Daachun/godot-spatial-plugin @ 37bf74c](https://github.com/Daachun/godot-spatial-plugin/tree/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed)。本分支保留了 `addons/pico_spatial/` 和 `native/`，使用 PICO Spatial SDK 6.3.4，将 Godot Android 运行库对齐到 4.7.1，并调整了应用 ID、图标、运行包入口及按钮材质处理。上游能力范围见[兼容性说明](https://github.com/Daachun/godot-spatial-plugin/blob/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed/docs/compatibility.md)。
