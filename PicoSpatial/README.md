# InModifiedYear · PICO 随机生态盒

v0.6.0（版本号 6）面向 PICO Space Pro 的 PICO OS 6 共享空间。开发包包含 ARM64 和 x86-64 运行库，最低 Android API 35。应用 ID 为 `com.inmodifiedyear.pico`。APK 使用 Android 调试密钥签名。

## 观察与操作

打开应用会生成一盒新地貌，顶部显示六位种子、地貌、气候和生长阶段。点「换一盒」更换种子。

### 移动视角

双手分别捏住木托盘的两处，拉开放大，合拢缩小，同向移动可平移，绕竖直轴转动双手可旋转。松开一只手后，会从余下那只手的当前位置重新计算拖动。视角操作只改变生态盒在共享空间中的位置、朝向和大小，保留种子、地理尺度和演替进度。

| 单手操作 | 效果 |
| --- | --- |
| 「旋转」后拖动托盘 | 左右旋转，上下调节俯仰。启动时默认选中 |
| 「平移」后拖动托盘 | 随手移动，靠近共享窗口或界面边界时停止 |
| 「放大」「缩小」 | 每次按 1.15 倍调整，范围为 0.5 至 1.6 倍 |
| 「视角复位」 | 恢复初始位置、大小、朝向和旋转模式，不重置生态 |

调音、调纬或阅读图鉴时会暂停托盘手势。收起面板后即可继续操作。隐藏界面后仍可单手拖动或双手调整视角，轻点托盘恢复界面。

### 观察生态

- 「生态图鉴」收录 11 种植物、7 种动物和 5 种伴生形态。翻页查看适温和观察线索，点「本盒下一种」切换当前可见物种。已发现条目显示立体标本和初见方位。记录在新生态盒成功显示后写入本机 `user://field_guide.cfg`。近海游鱼在当前水面下不可见，未列入收集目标。
- 「重置」保留当前种子和尺度，恢复本盒的初始纬度、生长阶段和观看角度。
- 「默认生态」回到北纬 38° 的封闭湖盆，使用最接近桌面初始 256 m 的 250 m 档。点「换一盒」可重新随机生成地貌。
- 「纬度」可在南纬 80° 至北纬 80° 之间滑动预览切片，也可按南北按钮逐度调整。点「应用」后再更新气候和生物，保留种子、尺度与生长阶段。点「取消」放弃调整。

点尺度按钮在 250 m、500 m、1 km 之间循环。改变的是以盒心为原点的观察范围，托盘的物理大小保持不变。切换尺度保留种子、纬度和生长阶段。上次成功显示的尺度会保存在本机，旧版 2 km 和 4 km 设置会回落到 1 km。

每经过 32 秒，生态由萌发进入生长，再进入繁盛。点「暂停」可同时暂停演替、飞鸟和云。生成期间可继续观察上一盒，新模型加载失败时会保留原来的画面。空间版只提供生态盒。五个演示关卡、十五个教学关卡、目标和画笔均未打包。

点「声音」打开混音面板。可拖动滑块、点加减按钮或独立静音，分别调整总音量、天气、水域、动植物和交互音。旧版存档的水域音量和静音状态初次沿用天气设置，之后独立保存。点「收起」后可继续拖动托盘。暂停时岸浪与海浪声同时停下，其他环境声减弱，新鸟鸣和虫鸣暂缓触发。

## 构建与安装

在工作树根目录使用 Windows PowerShell 5.1。需要 Godot 4.7.1 .NET、.NET 8 或更高版本 SDK、支持 Vulkan 计算的 GPU、glslangValidator、Python 3.9+、JDK 17、Android SDK Platform 36、Build-Tools 35.0.0 和 Platform-Tools。界面使用仓库内的 Noto Sans SC 字体和纸张素材，构建时无需安装字体。首次安装 Python 包和解析 Gradle 依赖需要联网。

```powershell
python.exe -m venv .\PicoSpatial\build\py
.\PicoSpatial\build\py\Scripts\python.exe -m pip install vulkan==1.3.275.1
.\PicoSpatial\Build.ps1
```

前两行仅在首次配置时运行。也可用 `-Python` 和 `-Glslang` 指定已配置好的解释器及编译器。构建的 Godot 步骤全部使用 `--headless --audio-driver Dummy`。无头驱动没有渲染设备，`tools/SolveWatershed.py` 通过独立 Vulkan 计算队列执行同一套 SPIR-V，生成启动模型和回归测试所用的高度图。头显每次换盒仍使用 Godot 的 RenderingDevice，测试用随机高度图不进 APK。默认湖盆来自主工程的预设 4，构建时单独生成并打包 `Generated/Sandbox.r16`。

可通过参数 `-Godot`、`-JavaHome`、`-AndroidSdk` 或环境变量 `GODOT4_MONO`、`JAVA_HOME`、`ANDROID_HOME` 指定路径。脚本还会读取本地 `PicoSpatial/build/toolchain.json` 中的同名参数。物种资源和烘焙代码均未变动时可用 `-SkipBake`。日志在 `PicoSpatial/build/logs/`。

构建完成后在已开启调试的 PICO 设备上安装。若有多台设备，请为 adb 指定序列号。

```powershell
adb devices -l
adb install -r .\Export\InModifiedYear-PICO.apk
adb shell am start -W -n com.inmodifiedyear.pico/dev.godot.picospatial.LaunchActivity
```

## 画面和性能验证

桌面对照版支持 N 换一盒、Home 回到默认生态、R 重置、L 调纬、J 查看图鉴、F1 显示或隐藏界面、S 改变地理尺度、滚轮调整视角大小、空格暂停、A 和 D 旋转、M 调音、Esc 收起面板或恢复界面。桌面对照版使用 Forward+，匹配主工程的正午光色和色调映射。模型顶点颜色以线性 RGB 保存，使用兼容渲染器直接预览会使中间调偏暗。

- Android 端使用 PICO Spatial SDK 6.3.4 的空间指针事件，根据两个接触点的距离比、水平夹角和中点位移计算缩放、旋转和平移。只处理按下时命中木托盘的指针。`Ecobox/TableView.gd` 约束桌面和云团的活动范围，控制面板留在固定位置。视角变化不触发地形计算或模型上传。

- `tools/BakeWatershed.gd` 从主工程的 `sim_master.glsl` 和 `sim_watershed.glsl` 编译计算着色器。`Ecobox/MasterHeight.gd` 按种子选择 8 类地质基底之一，按 2 m 间距生成中心区域及边界，在 GPU 上运行 48 轮侵蚀。更换尺度复用同一份高度图。设备不支持 R16F 存储写入时，使用 R32F 并在写入时保留 PC 的量化精度。`Climate.gd` 按 `GameBootstrap.Roll` 的顺序复现气候参数。
- `Ecobox/Water.gd` 把三向涌浪、风纹和退潮光泽写入法线及顶点色。主波沿最强入海洋流方向滚动，无有效入流时跟随风向。开阔海面最多用五个共用网格的动态波光表现滚动，不显示洋流示踪线。沿开放海岸筛选最多 12 个浅滩区域，共享一个小型浪花模型。模型变换跟随 26 秒岸浪音轨的七次拍岸，只在水面范围内移动。陡坡、内陆洼地及空间不足的岸线不生成动态浪花。
- `../Scripts/PicoBake/` 从主工程烘焙物种和伴生植物的模型。头显使用 193 × 193 顶点的地形网格和 8 × 8 分块索引，额外细分海岸。演替复用已有地形。PC 的三档取景 LOD 和远景动物阴影由桌面渲染器控制。空间版按物体尺寸选择模型精度，将接触阴影写入地面颜色。
- `tools/Compose.gd` 使用空间插件导出启动模型和操作面板。`Diorama.gd` 在后台生成新生态盒。`LandscapeGlb.gd` 将地表、剖面和生物写成一个 GLB。Android 端通过只读文件映射替换模型。飞鸟和浪花每秒最多更新 30 次。`Ecobox/Sky.gd` 以三种模型组成最多九个云团，独立调整高度、朝向与风中漂移，每秒最多更新 10 次。共享空间由 PICO 原生渲染器调度，Android 运行包不设桌面的 60 FPS 上限。
- 构建从主工程导入 34 个单声道 WAV、`foley.cfg` 和五路总线布局。按源文件内容刷新导入缓存，并在导出后逐个比对包内音频数据。`Ecobox/Soundscape.gd` 按海岸开敞度、连通水域、局地洋流、降水量和生物位置分配声源。近距离增益按声源包络封顶。监听点固定在共享窗口前方，旋转托盘和飞鸟移动会改变声像，不跟踪头部姿态。空间版没有淡水流速、画笔或雷击事件，不触发对应音效。
- 构建会运行 JVM 单测，校验 APK 签名、16 KiB 对齐和模型引用，再从成品中提取运行包和场景清单。在隔离目录下用模拟桥验证八类地貌参考点、默认湖盆、调纬、尺度、演替、界面隐藏与恢复、面板边界、声道分离、混音迁移、浪花与波光运动、加载失败回退。

头显画面由 PICO 原生空间渲染器呈现。Godot 只在更换种子时提交 Vulkan 地形计算，关闭常规画面渲染循环，保留交互和音频处理。桌面预览不能验证头显光照、手势命中、实际听感、帧率或内存峰值。空间版不启用桌面移轴景深，使用三个阶段表现生态演替。PC 的连续水文模拟、实时水面折射、体积天气、昼夜循环和完整生态求解尚未移植。

基于 [Daachun/godot-spatial-plugin 37bf74c](https://github.com/Daachun/godot-spatial-plugin/tree/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed)，使用 PICO Spatial SDK 6.3.4 和 Godot Android 4.7.1。本分支扩展了插件的场景同步和运行时模型替换。详见[上游兼容性说明](https://github.com/Daachun/godot-spatial-plugin/blob/37bf74c17b311e3ba5210f2b7baf3aaa273c79ed/docs/compatibility.md)。
