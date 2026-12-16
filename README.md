# InModifiedYear — Godot 4.7.1 (.NET 8 / C# + Compute Shader) 主工程

本仓库为 **InModifiedYear** 的游戏工程仓库（引擎：Godot 4.7.1，脚本：.NET 8 / C#，核心地形气候模拟：GLSL Compute Shader）。

## PICO 分支

本分支启动时进入随机生态盒，可回到默认湖盆、调节纬度或浏览生态图鉴。尺度上限为 1 km。空间版支持双手缩放、平移、旋转与单手操作，排除演示关卡、教学关卡和画笔。根目录是桌面对照工程，[PICO 空间版](PicoSpatial/README.md) 是独立 Godot 子项目。在 Windows PowerShell 中运行 `.\PicoSpatial\Build.ps1` 可重新烘焙物种、运行测试并生成 `Export\InModifiedYear-PICO.apk`。

## 协作与目录规范
- **规划与交接文档**：所有玩法设计、数值公式、系统架构与交接任务单均位于 `../docs/`，请勿在本工程内重复存放大型设计文档。
- **临时文件**：编译日志、测试脚本、临时截图与中间产物请统一输出至 `../temp/`，该目录允许随时清空且不纳入 Git 管理。
- **实现流程**：由规划端（Gemini）在 `../docs/03_handoffs/` 发布 `Status: READY` 的原子任务单（`TASK-XXX`），实现端（GPT6.3Astra / T3code）严格按任务单范围在本仓库完成开发并回填回执，随后由 Gemini 与用户完成验证。
