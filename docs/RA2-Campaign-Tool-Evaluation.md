# 红警 2 战役地图工具选型

2026 年 12 月 6 日核对 GitHub 的源码、发布和文档。按战役编辑范围、日常操作、对原版 RA2/YR 或 Mod 的适配，以及能否把文件编辑做成可验证的 CLI 评估。易用性结论来自功能和工作流对比，当前环境完成的是 Linux CLI 实测。

| 项目 | 战役工作流 | 维护与自动化 | 结论 |
| --- | --- | --- | --- |
| CnCNet World-Altering Editor | 现代地图与任务编辑器。触发器图、任务小队、脚本、地形生成和灯光预览。新版 MCP 有成组提交的任务逻辑操作 | C#、.NET 8。稳定版 `v1.9.9.3` 发布于日本时间 2026-11-29，默认分支最新检视提交为 `1e8bbd5`。桌面版要求 Windows、DirectX | 综合 GUI 首选。已有格式模型、配置和自动化基础，最适合做本次 CLI。[项目](https://github.com/CnCNet/WorldAlteringEditor) · [发布](https://github.com/CnCNet/WorldAlteringEditor/releases/tag/v1.9.9.3) · [MCP 文档](https://github.com/CnCNet/WorldAlteringEditor/blob/master/docs/MCP-Scripting-API.md) |
| handama/FA2sp HDM | 熟悉的 FinalAlert 2 工作流。触发器局部变量、小队路径点可跳转，支持 YR、Mental Omega、Red Resurrection 的打包配置 | `HE_1.5.3` 于 2026-10-01 加入 Lua 打开和保存地图。README 沿用了上游停更提示，HDM 自己在 2026-10-22 仍有提交。构建和运行依赖 32 位 Windows 宿主和注入式架构 | 现有中文 FA2 工作流或既有 Mod 配套仍适合 HDM。Lua 调用运行在宿主内，改成跨平台文件 CLI 的成本高。[项目](https://github.com/handama/FA2sp) · [HDM 发布](https://github.com/handama/FA2sp/releases/tag/HE_1.5.3) · [架构和打包配置](https://github.com/handama/FA2sp/blob/f2a461f1788b0ce0667a58ca69f1a931d8be946c/agents.md) |
| EA FinalAlert 2 / FinalSun | 传统原版任务编辑流程。源码和 FAData.ini 可用来核对触发器、对象和地图格式 | GPL-3.0。仍以 Windows 桌面工具链为主，GitHub 仓库未发布 Releases | 格式兼容性参考。CLI 需要从旧 UI 架构抽出更多逻辑。[项目和构建](https://github.com/electronicarts/CNC_TS_and_RA2_Mission_Editor) · [FAData.ini](https://github.com/electronicarts/CNC_TS_and_RA2_Mission_Editor/blob/main/MissionEditor/data/FinalAlert2/FAData.ini) |
| secsome/FA2sp Remastered | 基于 EA 发布的 FinalAlert 2 源码迁移 FA2sp 改进，保留原来的任务编辑方式 | 项目目标由注入切向原生源码，检视时没有 GitHub Release，默认分支最近代码提交为 2025-02-02 | 可用于考察经典编辑器的演进。这次选择 WAE 的任务模型和配置接口做 CLI。[项目](https://github.com/secsome/FA2sp_Remastered) · [提交](https://github.com/secsome/FA2sp_Remastered/commit/06ddcf452020d5eb402e1a7b78830f08cb0fff5d) |
| Yuri0314/SmartAlert | WAE 的自然语言编辑分支，面向原版 RA2/YR 和 Mental Omega | 项目侧重在桌面编辑器内接入 LLM。检视时没有 GitHub Release | 可以对照自然语言交互设计。文件级命令和 Linux 自动化沿用 WAE 的开放模型。[项目](https://github.com/Yuri0314/SmartAlert) |
| Starkku/MapTool | 批量改地块、覆盖物、对象和地形主题，可用转换配置跨地图迁移 | 已有 CLI，用于可重复的地图批处理 | 适合地块和对象批量转换。战役触发器、标签和任务链超出主要用途。[项目与命令示例](https://github.com/Starkku/MapTool) |
| zzattack/ccmaps-net | 以渲染地图和生成预览为主，提供命令行方式 | 支持 RA2/YR 与 TS 系列地图。渲染需要对应游戏资源 | 适合作为预览环节的工具。[项目](https://github.com/zzattack/ccmaps-net) |

本次实现从 WAE 的 `yr` 分支提交 `72b374d` 起步。CLI 共享 WAE 的触发动作格式与地图边界逻辑，引入 YR、RA2 和 TS 的触发器配置与 Mod 覆盖。已有 WAE MCP 连接 GUI 中打开的地图，本次 CLI 直接以文件为输入，提供 JSON 输出、补丁预演、引用检查和输出提交，可进入命令行 Agent 工作流。[WAE YR 基线](https://github.com/CnCNet/WorldAlteringEditor/tree/72b374d16d319f04f415a43aa19d1a726f7eac71) · [WAE MCP 工作流](https://github.com/CnCNet/WorldAlteringEditor/releases/tag/v1.9.9.3)
