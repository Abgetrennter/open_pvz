# OpenPVZ 文档索引（v2.1）

- 状态：当前事实

> OpenPVZ 已按 [ADR-009](decisions/ADR-009-v2-csharp-core-and-procedural-glitch.md) 与 [ADR-010](decisions/ADR-010-v21-composable-stage-and-pure-asset-packs.md) 演进为 **v2.1 纯 C# 2.5D 连续可组合内核 + 纯资产扩展包 + Godot 4.6 (.NET) 薄表现与独立节点树演播壳**（旧版 GDScript Mechanic-first 架构永久归档于 git tag `archive/v1-mechanic-first`）。

## 当前真相源入口

1. **项目定位与协作红线**：[AGENTS.md](../AGENTS.md)
2. **架构总览与快速上手**：[README.md](../README.md)
3. **系统级决策记录（ADR）**：[decisions/README.md](decisions/README.md) · [ADR-010 v2.1 可组合舞台与纯资产扩展包](decisions/ADR-010-v21-composable-stage-and-pure-asset-packs.md)
4. **工程清单（机器可读）**：[OpenPvz.sln](../OpenPvz.sln) · [project.godot](../project.godot) · [validation_scenarios.json](../tools/validation_scenarios.json)
5. **治理与贡献规范**：[29-文档规范与维护约定.md](05-governance/29-文档规范与维护约定.md) · [contributor-guide.md](05-governance/contributor-guide.md) · [37-历史归档与退役文档索引.md](05-governance/37-历史归档与退役文档索引.md)

## 历史专题页说明（v1 参考，已由 ADR-009 / ADR-010 取代）

`wiki/01-overview/` 至 `wiki/04-validation/` 下的历史页面记录了 v1 Mechanic-first 阶段的推导过程、视觉/音频目标与原版机制专题，保留用于背景查阅，不再作为当前 v2.1 代码结构的契约依据；涉及当前运行时实现时以 `src/`、`packs/`、`tests/` 与 [ADR-010](decisions/ADR-010-v21-composable-stage-and-pure-asset-packs.md) 为唯一真相源。
