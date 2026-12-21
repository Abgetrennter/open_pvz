# Open PVZ (v2)

`Open PVZ` 是一个采用 **`GPL-3.0-or-later`** 许可的开放、高表现力 PVZ-like 确定性规则引擎与演播沙盒（其中游戏无关子库 `src/ProceduralGlitch.Core/` 额外标注 **`MIT`** 许可，便于跨项目复用）。

> **核心定位**：**「不穿帮的经典 PvZ 1 体感基线」 × 「扩展包叠加涌现 / TMTRAINER 程序化错误技演播厅（优先自用爽玩与确定性出片）」**

*(注：旧版 GDScript Mechanic-first 架构完整封存于 git tag `archive/v1-mechanic-first`。)*

## 三层架构总览

1. **`src/ProceduralGlitch.Core/`（纯 C# `netstandard2.1`，MIT，零引擎依赖）**
   - 单种子拆分 `LogicRng` / `VisualRng`，确保表现层与本地化变更永不影响战斗结果；
   - 预算制 + 约 5% 混沌破界 + 75% `CHAIN` 链式生成循环；
   - UTF-8 合法化伪故障文本合成、切片拼图配方与防雪崩 `ProceduralRuleDispatcher`（递归深度锁 + 每 tick 广度配额）。
2. **`src/OpenPvz.Core/`（纯 C# `net8.0`，零 Godot 依赖）**
   - **4 核心原语**：显式 100Hz `World`、分层数值管道 `PropertySet`、实体/格位/全局三层作用域 `Buff & Aura`、两阶段 `Before`（可拦截改写，按 `Priority` 稳定排序）+ `After`（因果与 `CHAIN`）`EventPipeline & RuleRuntime`；
   - **8 类统一实体宇宙**：Plant / Zombie / Projectile（紧凑池化无节点）/ GridItem / Collectible / Mechanism（带 `ProtectedFromGlitch` 保护）/ GridCell-Zone / HealthLayers Armor；
   - 经典标杆单位通过 `UnitDef.CustomTick` 装配状态机（`World` 零实体 ID 硬编码），并严格对齐 `de-pvz` 校勘；跨包非破坏性叠加（Overlay）与错误技种子原生运行在同一条规则管线上。
3. **`src/OpenPvz.Godot/`（Godot 4.6 `.NET` 薄表现与演播壳）**
   - **通道 A**：原路径保留 `scripts/visual/reanim/` 原生 Reanim 播放器，本机挂载 `classic_original_assets` 时零重导直出经典动画，公开仓 `mount=none` 时优雅降级为内置矢量占位；
   - **通道 B**：纯 C# `MultiMeshInstance2D` 批渲染海量投射物及 2.5D 地面阴影；
   - **通道 C**：离屏 `Image` 切片图集 + `Blind / Hinted / Analyzed` 三档卡牌透明度；
   - **通道 D**：`SimTime` 锁定闪白/爆破光圈、40ms 冷却去重 SFX 计数钩子（实际 `AudioStreamPlayer` 语音池待 Slice 1 接入）与 `--write-movie` 确定性演播控制台。

## 快速构建与验证

```powershell
# 1. 纯 C# 核心编译与单测（确定性、de-pvz 校勘、跨包叠加、错误技混沌压测）
dotnet build OpenPvz.sln
dotnet test tests/OpenPvz.Tests/OpenPvz.Tests.csproj

# 2. 公开仓完整门禁（mount=none 下通过）
pwsh -NoProfile -File tools/run_all_validations.ps1
pwsh -NoProfile -File tools/check_docs_health.ps1
pwsh -NoProfile -File tools/check_public_extension_release_guardrails.ps1

# 3. 确定性录片（可选 --enable-classic-assets）
godot --path . --write-movie artifacts/capture/demo.avi --fixed-fps 60 -- --studio-demo --seed=2026C0DE --capture-seconds=10
```

## 演播控制台快捷键

- `1`–`5`：切换向日葵 / 豌豆射手 / 坚果 / 火炬树桩 / 当前故障种子包，左键点击草坪种植
- `G`：滚动生成一颗新 `uint32 seed` 的故障种子包（即时合成切片图标与规则）
- `Tab`：切换 `Blind` / `Hinted` / `Analyzed` 三档信息透明度
- `Space`：暂停/继续 100Hz 仿真（`SimClockBridge` 同步定格所有 Reanim 动画与表现特效）
- `R`：按当前种子重置战场确定性重演
