# Open PVZ (v2.1)

`Open PVZ` 是一个采用 **`GPL-3.0-or-later`** 许可的开放、高表现力 PVZ-like 确定性规则引擎与演播沙盒（其中游戏无关子库 `src/ProceduralGlitch.Core/` 额外标注 **`MIT`** 许可，便于跨项目复用）。

> **核心定位**：**「2.5D 连续可组合舞台 × 纯资产跨包并入 × Noita/TMTRAINER 递归链式涌现演播厅（优先自用爽玩与确定性出片）」**

*(注：旧版 GDScript Mechanic-first 架构完整封存于 git tag `archive/v1-mechanic-first`；v2.1 架构决策详见 [ADR-010](wiki/decisions/ADR-010-v21-composable-stage-and-pure-asset-packs.md)。)*

## 架构总览（引擎原子 × 纯资产包）

1. **`src/ProceduralGlitch.Core/`（纯 C# `netstandard2.1`，MIT，零引擎依赖）**
   - 单种子拆分 `LogicRng` / `VisualRng`，确保表现层变更永不影响战斗确定性；
   - 预算制 + 约 5% 混沌破界 + 75% `CHAIN` 链式生成循环、UTF-8 清洗伪乱码文本与 8×8 切片拼图配方。
2. **`src/OpenPvz.Core/`（纯 C# `net8.0`，零 Godot 依赖，零硬编码物种）**
   - **2.5D 连续舞台**：`Vec3(X, Y, Z)` 连续物理与可选参考格网 `StageGrid`；
   - **统一递归 `EffectNode` 树 + 叠加动力学 `ΣΔv`**：手写 Pack JSON、跨包叠加包（`OverlayDef`）、演播厅现场编辑与 `GlitchTreeGenerator` 程序化错误树完全同构；原生支持弹幕载荷槽（`on_hit` / `on_timer` / `while_flying` / `on_expire`）、显式 `order` 升序 `Before` 阶段、参数化基础行为 `BehaviorSpec` 与四道防雪崩熔断阀；
   - **纯资产 `PackLoader`**：按 `(LoadOrder, PackId)` 确定性并入公开 `packs/` 与可选私有 `local_packs/`、`local_extensions/`（新 ID 扩充总库、同 ID 高优先级覆盖，零脚本/DLL 宿主）。
3. **`packs/`（100% 纯 JSON 公开内容包）**
   - `packs/pvz1_core/`：经典 PvZ 1 演员、5×9 演播草坪舞台预设与矢量占位视觉映射（不依赖任何私有素材即可独立运行）；
   - `packs/chaos_demo/`：递归载荷链标杆演员（`chaos:void_weaver` 虚空织链花）与跨包豌豆分裂叠加包（`chaos:noita_pea_split`）。
4. **`src/OpenPvz.Godot/`（Godot 4.6 `.NET` 薄表现与独立节点树演播壳）**
   - 16:9 演播舞台：原生 `scripts/visual/reanim/` 零重导桥接、弯曲拖尾 `MultiMeshInstance2D` 弹幕、旋转黑洞/冰面/加速场域、贝塞尔因果弧线与动态护甲剪影；
   - 独立可折叠/弹出 `ChainInspectorPanel`：按核心只读 `NodeTraceEvent` 实时点亮执行节点（暂停即定格），支持一键 `换槽`、`Before` 调序、`局部变异`、`换种新树` 与导出标准 Pack JSON。

## 快速构建与验证

```powershell
# 1. 纯 C# 核心编译与单测（跨包并入、Before 显式顺序、ΣΔv 动力学、de-pvz 校勘、千种子混沌压测）
dotnet build OpenPvz.sln
dotnet test tests/OpenPvz.Tests/OpenPvz.Tests.csproj

# 2. 公开仓完整门禁（mount=none 下通过）
pwsh -NoProfile -File tools/run_all_validations.ps1
pwsh -NoProfile -File tools/check_docs_health.ps1
pwsh -NoProfile -File tools/check_public_extension_release_guardrails.ps1

# 3. 确定性录片（可选 --enable-classic-assets 与 --hide-inspector）
godot --path . --write-movie artifacts/capture/demo.avi --fixed-fps 60 -- --studio-demo --seed=2026C0DE --capture-seconds=8
```

## 演播控制台操作

- **左键点击舞台演员 / 暂停态弹幕**：聚焦并在右侧 `ChainInspectorPanel` 查看其实时点亮的递归 `EffectNode` 树；左键点空地或右键随时种植当前选中卡牌
- **`1`–`7`**：切换底栏由合并扩展包自动生成的植物卡与当前错误树种子卡
- **`F2`**：折叠/展开 `ChainInspectorPanel`（也支持面板右上角「弹出窗口」拆成独立窗口）
- **`G` / `Space` / `R`**：换新错误树种子 / 暂停定格仿真与轨迹高亮 / 按当前种子确定性重演
