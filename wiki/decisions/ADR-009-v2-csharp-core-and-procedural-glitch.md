# ADR-009：v2 纯 C# 确定性内核（4 原语）与原生程序化错误技换血

- 状态：已采纳（supersedes ADR-002 / ADR-003 / ADR-007 的 GDScript Mechanic-first 编译器与多单例注册表）
- 历史锚点：v1 完整状态永久封存于不可变 git tag `archive/v1-mechanic-first`

## 背景与痛点

v1 的 Mechanic-first GDScript 编译链验证了确定性与自动化回归价值，但在面向新定位「不穿帮经典 PvZ 基线 × 规则涌现 / TMTRAINER 程序化错误技演播厅」时存在结构性错配：

1. **偶然复杂性过高**：大量体量集中在全局 Autoload 注册表、松散字典白名单校验、编译链与大量碎裂 `.tres` 资源中；
2. **横向涌现能力受限**：缺少跨包非破坏性叠加（Overlay）、`Before` 阶段事前拦截改写、通用分层数值管道（`PropertySet`）与自动维护 `Aura`，以及原生 `CHAIN` 与单帧广度熔断；
3. **热路径与跨仓复用受限**：GDScript 热路径字典深拷贝与动态校验拉低高密度弹幕上限，且无法与周边 C# 项目共享 `ProceduralGlitch.Core`。

## 决策

1. **三层强类型工程分层**：
   - `src/ProceduralGlitch.Core/`（`netstandard2.1`，独立标注 `MIT`，零引擎依赖）：单种子拆分 `LogicRng`/`VisualRng`、预算 + 约 5% 破界 + 75% `CHAIN` 生成器、UTF-8 清洗伪乱码文本、切片配方与防雪崩 `ProceduralRuleDispatcher`。
   - `src/OpenPvz.Core/`（`net8.0`，`GPL-3.0-or-later`，零 Godot 依赖）：以 **4 个正交原语**（显式 `World`、分层 `PropertySet`、三层作用域 `Buff & Aura`、两阶段 `Before/After` `EventPipeline & RuleRuntime`）统一承载 **8 类实体宇宙**（Plant / Zombie / Projectile / GridItem / Collectible / Mechanism / GridCell-Zone / HealthLayers Armor）；单位专属状态机通过 `UnitDef.CustomTick` 挂载，`World` 主循环零实体 ID 硬编码。
   - `src/OpenPvz.Godot/`（Godot 4.6 `.NET`）：单向只读四通道表现与演播壳（通道 A 原路径保留 `scripts/visual/reanim/` 零重导复用 `classic_original_assets`；通道 B `MultiMeshInstance2D` 合批弹幕；通道 C 切片图集与三档透明度；通道 D `SimTime` 锁定闪白/光圈、40ms 冷却去重 SFX 计数钩子与 `--write-movie` 导演控制台；`AudioStreamPlayer` 语音池留待 Slice 1 接入）。
2. **保留硬资产**：完整保留 `scripts/visual/reanim/`、`tools/reanim_importer/`、`classic_original_assets` 外部挂载隔离（公开门禁须 `mount=none` 通过）以及 `knowledge/` 全部 `de-pvz` 勘误成果。

## 影响范围

- **受影响目录**：新增 `OpenPvz.sln`、`OpenPvz.Godot.csproj`、`src/`、`tests/`、`scenes/studio/`；保留 `scripts/visual/reanim/`、`tools/reanim_importer/` 与文档/守卫脚本；v1 旧运行期代码移除（完整可读于 `archive/v1-mechanic-first`）。
- **门禁与工作流**：`tools/run_validation.ps1` 与 `tools/run_all_validations.ps1` 切换为 `dotnet test` + Godot 4.6 `.NET` 无头确定性哈希双跑校验，继续与根仓 `env/gate.ps1` 无缝衔接。
