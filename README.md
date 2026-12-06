# wae-cli

基于 CnCNet World-Altering Editor 的无界面战役地图 CLI。支持原版《红色警戒 2》、《尤里的复仇》、Tiberian Sun，以及使用同类 Westwood 地图文本格式的 Mod。可在 Windows、Linux 和 macOS 上通过 .NET 8 运行。CLI 使用地图文件作为输入，运行不需要图形界面或游戏安装目录。

[下载便携版](https://github.com/shinpei710/wae-cli/releases/latest) · [项目选型报告](docs/RA2-Campaign-Tool-Evaluation.md)

## 运行

下载便携包后解压，安装 .NET 8 Runtime，然后运行 `dotnet wae-cli.dll --help`。从源码构建需要 .NET 8 SDK。

```sh
dotnet build src/MapEditorCli/MapEditorCli.csproj -c Release
dotnet src/MapEditorCli/bin/Release/net8.0/wae-cli.dll --version
```

下文假设当前目录包含解压后的 `wae-cli.dll`。在已有地图上编辑任务逻辑。

```sh
dotnet wae-cli.dll inspect mission.map --game ra2
dotnet wae-cli.dll inspect mission.map --section TeamTypes --limit 25
dotnet wae-cli.dll catalog --game ra2 --kind action --query "Create Team"
dotnet wae-cli.dll schema
dotnet wae-cli.dll apply mission.map --game ra2 --patch mission.patch.json --dry-run
dotnet wae-cli.dll apply mission.map --game ra2 --patch mission.patch.json --output mission-edited.map
dotnet wae-cli.dll inspect mission-edited.map --game ra2 --trigger 01000000
dotnet wae-cli.dll validate mission-edited.map --game ra2
```

## Agent Skill 和 DeepSeek Harness

### Agent Skill

在 Codex 中打开本仓库时，项目级 [wae-cli Skill](.agents/skills/wae-cli/SKILL.md) 可自动发现。也可以把整个 `.agents/skills/wae-cli/` 目录复制到 Agent 使用的技能目录。使用支持 Agent Skills 的安装器时，可安装单个技能。

```sh
npx skills add shinpei710/wae-cli --skill wae-cli
```

解压便携包并安装 .NET 8 Runtime。把 `WAE_CLI_DLL` 指向 `wae-cli.dll` 的绝对路径，或者在调用 `dotnet` 时直接传入 DLL 路径。

制作带过场视频的战役时，按 Skill 中的[战役打包与验收流程](.agents/skills/wae-cli/SKILL.md#package-and-playtest-a-campaign-with-video)配置独立入口、任务衔接和影片资源。流程收录了《失联频段》的实机经验，包括 Ares 菜单配置、Windows 启动参数和 Bink 静音排查。

### DSH 插件

使用 Node.js 24.9 或更新版本以及兼容的 DSH（包括 `0.2.2-rc.5` 和 `0.2.3-alpha.3`）。安装后，插件会加载同一份 Skill，并注册 `wae_inspect`、`wae_catalog`、`wae_patch_schema`、`wae_apply` 和 `wae_validate`。

```sh
dsh plugin --profile web add github:shinpei710/wae-cli
export WAE_CLI_DLL="/absolute/path/to/wae-cli.dll"
dsh --profile web
```

Windows PowerShell 可用 `$env:WAE_CLI_DLL = 'C:\path\to\wae-cli.dll'` 给启动 DSH 的进程设置路径。也可以将下一段附加到 `$DSH_HOME/profiles/web/cordis.patch.yml` 的 YAML 列表中。修改后重启 profile。

```yaml
- id: dsh-wae-cli
  config:
    dllPath: '/absolute/path/to/wae-cli.dll'
```

插件通过 DSH 的本地 Shell 执行器调用 CLI，沿用会话工作目录和沙盒策略。`wae_apply` 默认预演。写入时提供 `dry_run: false` 和新的 `output_path`。卸载使用 `dsh plugin --profile web remove dsh-wae-cli`。

做带视频的战役时，用 `wae_inspect` 查询 `Basic` 段的 `Brief`、`Win` 和 `NextScenario`，用 `wae_apply` 预演并写入地图，再用 `wae_validate` 校验结构。随后按插件加载的同一份 [Skill](.agents/skills/wae-cli/SKILL.md#package-and-playtest-a-campaign-with-video)打包独立入口，在目标游戏里确认过场有声、关卡衔接和结局播放。

## 游戏与 Mod

| 参数 | 触发器定义 |
| --- | --- |
| `--game ra2` | WAE 红警 2 任务定义，按 EA FinalAlert 2 的 RA2/YR 区分去掉 YR 专用编号 |
| `--game yr` | WAE 的 YR 配置，包含原版 YR 的事件和动作 |
| `--game ts` | WAE `tsclient` 的定义，包括配置中列出的扩展。地图能用哪些扩展取决于实际游戏运行时 |
| `--game auto` | 默认值。对 `.yrm` 使用 YR 定义。其余文件采用 RA2 与 TS 定义一致的触发器条目，避免从 `.map` 或 `.mpr` 扩展名猜游戏 |

Ares、Phobos、Mental Omega 等 Mod 可通过 `--events Events.ini --actions Actions.ini` 提供自己的**完整** WAE 格式定义。两个参数分别覆盖相应目录，亦可单独使用。定义按 WAE 的段落顺序编号，并支持 `IDOverride`。目录列出记录中各参数的位置、类型、缺省值和是否为固定值。可写参数的内容按地图格式填写为字符串。自定义规则、对象和游戏资源需要在目标游戏或 Mod 中验证。

```sh
dotnet wae-cli.dll catalog --game yr --events ./mod/Events.ini --actions ./mod/Actions.ini --kind event
```

## Agent 补丁协议

- `inspect` 获取源文件 SHA-256、地图尺寸、任务元数据和各段计数。用 `--section NAME [--id KEY]` 查 INI 段或单条记录，用 `--trigger ID` 同时获取解码结果、原始字段和标签。
- `catalog` 支持按事件或动作、编号和名称查询。列表命令支持 `--offset` 和 `--limit`，每页最多 1000 条。
- `schema` 输出补丁 JSON Schema。补丁有 `version: 1` 和按顺序执行的 `operations`。支持 `test`、`set`、`remove`、`set-waypoint`、`upsert-trigger`。`test` 的 `null` 表示条目不存在。完整替换一个触发器时，`upsert-trigger` 一次更新触发器、事件、动作和可选标签。单位、建筑、小队、脚本、任务编队、战役设置等普通 INI 数据可用 `set` 或 `remove` 编辑。
- `apply --patch -` 从标准输入读取补丁。`--dry-run` 返回改动、诊断和预计输出的 SHA-256。`--expect-sha256` 核对读取到的源快照。实际写入需要新路径，并通过同目录临时文件提交，已经存在的文件会触发冲突。
- `validate` 检查地图尺寸字段、坐标、触发器记录、标签、局部变量和部分交叉引用。当前定义里缺失的 Mod opcode 会产生警告。完整启动、胜负条件、外部游戏资源、地块和覆盖物压缩数据需要用 WAE 或目标游戏验证。
- 除帮助文本外，标准输出包含一个 JSON 对象。外层字段固定为 `protocolVersion`、`ok`、`data`、`error`。校验发现的问题位于 `data.issues`，每项包含 `severity`、`code`、`section`、`key` 和 `message`。

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功，可能有校验警告 |
| 2 | 参数、补丁格式、编码或查询输入错误 |
| 3 | 校验发现错误，输出地图未创建 |
| 4 | 源哈希、`test` 前置条件或目标路径冲突 |
| 5 | 文件读写错误 |

输入支持 UTF-8 和带 BOM 的 UTF-16/UTF-32。无 BOM 且无法按 UTF-8 解码时，默认用 ISO-8859-1 保留原字节。编辑 GBK/GB18030 或其他旧编码地图时，传入 `--encoding gb18030` 或相应编码名。局部编辑保留未改动的行、未知字段、压缩地形及缩略图。CLI 当前覆盖已有地图的任务逻辑编辑。地形绘制和生成走 WAE。

## 示例补丁

对一个原版 RA2 地图，用同一份补丁设置下一关，并添加一个在 10 秒后执行地图提示动作的触发器。示例在游戏中显示路径点 25 的信号弹，`(21,21)` 必须位于输入图的范围内，`Americans` 应存在于所用规则。若没有这些条件，按输入地图调整路径点和阵营。

```json
{
  "version": 1,
  "operations": [
    {"op": "test", "section": "Triggers", "key": "01000000", "value": null},
    {"op": "set", "section": "Basic", "key": "NextScenario", "value": "followup.map"},
    {"op": "set-waypoint", "id": 25, "x": 21, "y": 21},
    {
      "op": "upsert-trigger",
      "id": "01000000",
      "name": "Training flare",
      "house": "Americans",
      "events": [{"id": 13, "params": {"P2": "10"}}],
      "actions": [{"id": 8, "params": {"P7": "Z"}}],
      "tag": {"id": "01000001", "repeat": 0}
    }
  ]
}
```

## 验证与来源

```sh
python3 src/MapEditorCli/tests/smoke.py dotnet src/MapEditorCli/bin/Release/net8.0/wae-cli.dll
WAE_CLI_DLL="$PWD/src/MapEditorCli/bin/Release/net8.0/wae-cli.dll" npm test
```

项目继承 WAE 的 GPL-3.0-or-later 许可证。CLI 与桌面编辑器复用固定宽度的触发动作解析及等距地图边界检查。WAE 的动作和事件定义通过项目资源嵌入。

- [WAE YR 基线 72b374d](https://github.com/CnCNet/WorldAlteringEditor/tree/72b374d16d319f04f415a43aa19d1a726f7eac71)
- [WAE TSClient 定义 d73891c](https://github.com/CnCNet/WorldAlteringEditor/tree/d73891c78c55dea95fb53f4a81230dd8b7fd1219/src/TSMapEditor/Config/Default)
- [EA FinalAlert 2 的原版 RA2 和 YR 区分](https://github.com/electronicarts/CNC_TS_and_RA2_Mission_Editor/blob/6abf0f557469baea73079c6bf6550709e2e3584e/MissionEditor/data/FinalAlert2/FAData.ini)
