# ADR-010：v2.1 2.5D 连续舞台、统一递归 EffectNode 树、纯资产扩展包与独立链式节点树检视器

- 状态：已采纳（在 [ADR-009](ADR-009-v2-csharp-core-and-procedural-glitch.md) 之上收敛升级）
- 历史锚点：v1 GDScript Mechanic-first 架构保留于 git tag `archive/v1-mechanic-first`

## 背景与痛点

v2.0（ADR-009 Slice 0）跑通了纯 C# 确定性内核、Godot 4.6 `.NET` 薄表现壳与 `ProceduralGlitch.Core` 联调，但实测暴露出四类结构摩擦：

1. **三轨割裂与硬编码物种**：经典单位（`ClassicUnitCatalog`）、规则叠加包与程序化错误技仍走三套并行写法，且存在 `LawnBoard` 强行离散锁死行/列的假设；
2. **缺少 Noita 式空间递归与连续动力学**：缺少弹幕载荷槽（`on_hit` / `on_timer` / `while_flying` / `on_expire`）与可叠加连续矢量动力学 `v(t+1) = v(t) + ΣΔv_i`，导致链式涌现不够直观；
3. **跨世代资产并入模型未落地**：需要「引擎生长通用原子 × 扩展包纯资产 JSON/素材并入（如未来 `pvz2` 与 `pvz1` 同台混拼，同 ID 高优先级覆盖、新 ID 直接扩充）」；
4. **舞台与排错直觉不足**：缺独立可折叠/弹出的节点树检视器，难以实时看清某株植物或某发弹幕此刻触发了哪一条因果分支。

## 决策

1. **连续 2.5D 舞台（`Vec3`）**：移除 `LawnBoard` 离散锁死；以 `StageGrid`（可选参考格网）承载连续坐标 `(X, Y, Z)`，经典 5×9 草坪降格为扩展包内的一份标准舞台预设（`packs/pvz1_core/stages/grass_5x9.json`）。
2. **引擎生长通用原子 × 唯一统一可组合语法**：
   - `OpenPvz.Core` 彻底移除硬编码物种目录（删除 `ClassicUnitCatalog`），仅提供通用原语：
     - 递归 `EffectNode` 树（`spawn_projectile`、`area`、`batch_select`、`spawn_zone`、`sequence`/`CHAIN`、`scatter`、`delay`、`modify_context`、`damage`、`apply_status`、`push_pull`、`spawn_entity`、`convert`、`modify_stat`、`strip_layer`）；
     - 可叠加连续动力学 `DynamicsSpec`（`linear`、`sine_wave`、`homing`、`orbit`、`gravity_well`、`bounce`）；
     - 显式 `order` 升序执行的 `Before` 阶段（`before_fire` / `before_projectile_pass_near` / `before_damage`）与 `After` 触发器（含 `on_death`、`when_layer_destroyed`、`on_global_event`）；
     - 参数化基础行为 `BehaviorSpec`（`walk_and_bite`、`leap_once_over_blocker`、`lane_sweep_mechanism`）。
   - 手写 Pack JSON、跨包叠加规则（`OverlayDef`）、演播厅现场编辑与 `GlitchTreeGenerator` 程序化错误树完全同构，共用同一套 `EffectNode` 树与 `EffectExecutor`（具备载荷深度上限、同步递归深度上限、单 tick 节点求值配额与 `ProtectedFromGlitch` 四道防雪崩阀）。
3. **100% 纯资产扩展包与统一资产库并入（`PackLoader`）**：
   - 公开包位于 `packs/<pack_id>/`，本机私有素材包位于 `local_packs/` 或兼容挂载路径 `local_extensions/`（不引入脚本/DLL 宿主，新机制原子直接沉淀在引擎内）。
   - 按 `(LoadOrder, PackId)` 确定性顺序把所有已启用包的 `Actors`、`Overlays`、`Stages`、`Visuals`、`Audio` 并入全局 `MergedContentCatalog`：新 ID 扩充总库，同 ID 高 `LoadOrder` 覆盖，并零改造兼容现有 `classic_original_assets/asset_index.json` 与经典背景。
4. **直觉表现与独立紧凑节点树检视器（`ChainInspectorPanel`）**：
   - 16:9 演播画幅；投射物渲染带按载荷深度分色的弯曲运动拖尾；舞台绘制旋转黑洞/冰面/加速场域、贝塞尔因果弧线、原地中文浮字与动态护甲矢量剪影；
   - `ChainInspectorPanel` 为独立 `Control`，默认停靠右侧，支持 `F2` 折叠（干净录片）与弹出独立 `Window`；依据核心只读 `NodeTraceEvent` 实时点亮被执行的节点卡片（按 `SimTime` 衰减、暂停即定格），支持一键 `换槽`、`Before` 阶段 `↑/↓` 调序、`局部变异`、`换种新树` 与标准 Pack JSON 导出。

## 影响范围

- **核心与测试**：`src/OpenPvz.Core/` 新增 `Dynamics/`、`Effects/`、`Packs/` 与 `Simulation/StageGrid.cs`、`Glitch/GlitchTreeGenerator.cs`；删除 `LawnBoard.cs`、`ClassicUnitCatalog.cs`、`ProceduralGlitchAdapter.cs`；`tests/OpenPvz.Tests/` 覆盖跨包并入、`Before` 显式顺序、`ΣΔv` 动力学、Noita 载荷槽、`de-pvz` 校勘与千种子确定性压测。
- **公开资产包**：新增 `packs/pvz1_core/` 与 `packs/chaos_demo/`；移除旧占位 `extensions/`；公开守卫 `tools/check_public_extension_release_guardrails.ps1` 同步守护 `packs/` 零私有资产泄漏。
- **表现壳**：`src/OpenPvz.Godot/` 新增 `ChainInspectorPanel.cs`、`UiThemeHelper.cs`，重写 `VisualAssetCatalog.cs`、`ProjectileMultiMeshRenderer.cs`、`EntityViewHost.cs`、`StudioMain.cs`。
