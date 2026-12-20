# Open PVZ

`Open PVZ` 的主目标不是复刻原版《植物大战僵尸》，而是实现一个**开放、可组合、可扩展的 PVZ-like 规则引擎**。

这个引擎希望把"植物、僵尸、投射物、攻击、命中、死亡、轨迹、连锁"等机制拆解成更基础的语义与能力单元，从而支持：

- 自定义组合规则
- 加载外部扩展内容
- 重组原版或改版玩法
- 生成强组合、强叠加、强涌现的结果

其中，"错误技"不是与引擎并列的另一个方向，而是这个引擎当前最有辨识度、也最值得优先验证的一种能力表现。

## 项目定位

请把当前项目理解成三层：

1. **引擎层**
   目标是定义一套可组合的规则运行时，包括事件语义、效果执行、实体组合、连续行为和扩展加载。

2. **内容层**
   植物、僵尸、投射物、关卡模板、扩展包，都建立在引擎层之上。

3. **验证场景层**
   "错误技系统"是当前优先实现的核心验证场景，用来证明这套引擎确实能支撑高自由度组合与涌现。

## 架构总览

### 四层模型

1. **语义事件层** — "发生了什么"。事件如 `game.tick`、`entity.damaged`、`entity.died`、`projectile.hit` 通过 `EventBus`（autoload）流转。
2. **行为效果层** — "该做什么"。`EffectDef` -> `EffectNode`，由 `EffectExecutor` 执行。效果是原子化、可组合、可嵌套的。注册于 `EffectRegistry`。
3. **编译装配层** — "实体如何编译和组装"。`CombatArchetype` + `CombatMechanic[]` -> `MechanicCompiler` -> `RuntimeSpec` -> `EntityFactory` 实例化。冻结 Mechanic family 数量以 `scripts/core/defs/combat_mechanic.gd` 的 `ALLOWED_FAMILIES` 为准。注册于 `MechanicFamilyRegistry` / `MechanicTypeRegistry` / `MechanicCompilerRegistry`。
4. **连续行为层** — "持续对象如何更新"。抛射体使用 3D 逻辑 + 2D 投影；Controller 通过 `ControllerComponent` 每帧执行。

### 执行链

**离散事件链**：
```
EventBus -> TriggerComponent -> TriggerInstance -> RuleContext -> EffectExecutor -> Runtime Action -> EventBus
```

**编译链**（实例化时运行一次）：
```
Archetype + Mechanic[] -> NormalizedMechanicSet -> RuntimeSpec -> EntityFactory -> Runtime Nodes
```

**连续行为链**（每帧）：
```
_physics_process -> ControllerComponent -> ControllerRegistry -> Controller Strategy
```

### 全局单例 (Autoloads)

| 单例名 | 职责 |
|--------|------|
| `EventBus` | 事件分发，优先级订阅，历史追踪 |
| `DebugService` | 集中式日志：事件/触发器/效果/运行时快照/协议问题 |
| `SceneRegistry` | 场景与资源注册表，自动扫描 `data/combat/` |
| `MechanicFamilyRegistry` | Mechanic 一级 family 注册（冻结 family 清单见 `combat_mechanic.gd` `ALLOWED_FAMILIES`） |
| `MechanicTypeRegistry` | Mechanic type 注册（family 下的具体 type_id） |
| `MechanicCompilerRegistry` | Mechanic per-type 编译器 callable 注册与分发 |
| `DetectionRegistry` | 目标发现策略注册 |
| `TriggerRegistry` | 触发器定义与策略注册 |
| `EffectRegistry` | 效果定义与策略注册 |
| `ControllerRegistry` | Controller 策略注册 |
| `ProjectileMovementRegistry` | 抛射体 movement 定义注册与组件创建 |
| `MovementRegistry` | 实体 Movement 策略注册（`core.walk` / `core.leap_once` / `core.tunnel` / `core.hop_cycle` / `core.drive` 等） |
| `GameState` | 游戏状态管理（当前战斗、100Hz 仿真时间、实体 ID 分配、battle_seed） |
| `VisualCueRegistry` | 视觉提示注册 |
| `VisualFxRegistry` | 视觉特效注册 |
| `AudioCueRegistry` | 音频提示注册 |
| `VisualProfileRegistry` | 视觉外观档案注册 |
| `AssetRegistry` | 运行时资源索引与公私素材优雅降级查找 |

> 完整 Autoload 清单以 [project.godot](project.godot) 为唯一真相源；所有 registry 统一继承 `RegistryBase`（位于 `scripts/core/registry/`），共享注册、去重、信任检查、来源追踪和协议错误记录逻辑。

## 当前阶段

仓库已完成 **Mechanic-first 重构三阶段**，实体旧作者模型已归档，通用扩展插槽 v1 与规则基础设施第二轮已落地，战斗模式组织层 v1 已进入可验证基线，视觉反馈层骨架已合入主干。

更准确地说，当前状态是：

- 引擎主干、Mechanic-first 主链和战斗玩法层已经稳定落地
- Mechanic family 已冻结（清单见 `combat_mechanic.gd` `ALLOWED_FAMILIES`）：`Trigger / Targeting / Emission / Trajectory / HitPolicy / Payload / State / Lifecycle / Placement / Controller / Movement`
- 通用扩展插槽 v1 已落地：所有 registry 统一继承 `RegistryBase`，开放 slot 包括 `projectile_movement`、`mechanic_compilers`、`effects`、`triggers`、`detections`、`controllers`
- 战斗模式组织层 v1 已落地：`BattleModeHost / BattleModeDef / BattleRuleModule / BattleInputProfile / BattleObjectiveDef`
- 规则基础设施第二轮已落地：多维 liveness、`SpatialIndex` / `BattleManager.spatial_query(params)`、`height_range` 过滤、tick budget 监控
- 视觉反馈层骨架已合入：`VisualCueRegistry / VisualFxRegistry / AudioCueRegistry / VisualProfileRegistry` + `scripts/visual/` 运行时
- 实体替换/升级系统已落地
- 爆发间隔发射已支持：Emission mechanic 支持 burst interval 配置
- 错误技、扩展入口、扩展 effect 家族与守卫体系已经完成核心收口
- 主线已进入"archetype-only 内容、验证与支撑层规范同步"阶段

这意味着当前项目已经同时具备：

- 引擎主干：
  - 结构化事件链
  - 触发器与效果执行链
  - 实体运行时状态
  - 多维 liveness 与明确目标/伤害/碰撞语义
  - 投射体连续行为与高度命中模型
  - SpatialIndex 统一目标查询与 `height_range` 过滤
  - tick budget 运行时观测
  - 统一 Registry 注册体系（`RegistryBase` + `RegistryConfig` + `RegistryContributorDef`）
  - 视觉反馈层骨架（cue / fx / audio / profile 四个注册表 + 运行时分发）
- 内容与协议主链：
  - `CombatArchetype + CombatMechanic[] -> RuntimeSpec -> EntityFactory`（唯一正式入口）
  - 规则协议白名单与守卫
  - 冻结 Mechanic family（清单见 `combat_mechanic.gd` `ALLOWED_FAMILIES`），大量内置 type
  - 扩展包可通过 `MechanicCompilerDef` 在冻结 family 下新增 type
- 战斗玩法层：
  - 阳光与资源
  - 棋盘、占位与放置（含数据驱动放置验证与实体替换/升级）
  - 卡片、费用、冷却与手牌
  - 波次、战局阶段与胜负条件
  - 状态系统
  - 场上物件与机关
  - 战斗模式组织层（mode 定义、输入能力、规则模块、胜负条件）
- 内容与发射系统：
  - 大量 archetype（plants / zombies / field_objects）
  - 战斗数据资源（.tres）
  - 爆发间隔发射（burst interval）
  - 原版植物迁移展示
- 验证与展示：
  - 验证场景（smoke / core / extension / guardrail / showcase 分层）
  - 批量回归入口（支持受控并行）
  - Showcase 场景（含原版植物花园展示）
  - 可运行的 Demo 关卡
- 扩展体系：
  - 扩展包（样例、守卫、探测等）
  - 扩展包 smoke / chaos / guardrail 已进入稳定回归
  - `core.*` 由主仓独占，扩展包不得覆盖

## 当前项目现状

结合仓库当前实现，项目现状可以概括如下：

### 1. 引擎主干已经稳定

当前已经有正式运行时主链：

```text
EventBus -> TriggerInstance / EffectExecutor -> Projectile or Damage -> EventBus
```

并且已经接入：

- `EventData`、`RuleContext`、`ProtocolValidator`
- `EntityFactory`（archetype-only 入口）
- `BaseEntity / PlantRoot / ZombieRoot / ProjectileRoot`

### 2. 编译链与 Mechanic 系统已经完成三阶段重构

- 第一阶段：完成 archetype 入口、编译链骨架和首批 archetype 闭环
- 第二阶段：完成 `Controller / State / Lifecycle` 的最小正式路径
- 第三阶段：完成多 payload、per-type dispatch、确定性随机、独立实例化与迁移对照验证

### 3. 战斗玩法闭环已经形成

核心战斗子系统已经全部进入主干：

- `BattleEconomyState` — 阳光资源管理、天降阳光、消费验证
- `BattleBoardState` — 格子系统、放置验证、槽位类型/标签、实体替换/升级
- `BattleCardState` — 卡片手牌、费用消耗、冷却管理、放置请求
- `BattleFlowState` — 战斗阶段管理（preparing / running / victory / defeat）
- `BattleFieldObjectState` — 场上物件生成、管理、事件发射
- `BattleModeHost` — 模式运行时宿主：解析 mode_def、合并 override、驱动规则模块、评估目标
- `SpatialIndex` — 目标查询基础设施，负责 team/lane/tag/kind/x/radius/height_range 过滤和稳定排序

### 4. 通用扩展插槽 v1 已经落地

所有 registry 统一继承 `RegistryBase`，已开放 slot：

| Slot | Registry | 说明 |
|------|----------|------|
| `projectile_movement` | `ProjectileMovementRegistry` | linear / parabola / track |
| `mechanic_compilers` | `MechanicCompilerRegistry` | 扩展包可在冻结 family 下新增 type |
| `effects` | `EffectRegistry` | 保留现有成熟路径 |
| `triggers` | `TriggerRegistry` | 支持 strategy_script 注册 |
| `detections` | `DetectionRegistry` | 支持 strategy_script 注册 |
| `controllers` | `ControllerRegistry` | 支持 strategy_script 注册 |

### 5. 视觉反馈层骨架已合入

视觉反馈层采用与游戏 registry 一致的注册模式：

| Registry | 职责 |
|----------|------|
| `VisualCueRegistry` | 视觉提示注册 |
| `VisualFxRegistry` | 视觉特效注册 |
| `AudioCueRegistry` | 音频提示注册 |
| `VisualProfileRegistry` | 角色视觉外观档案注册 |

运行时组件：`scripts/visual/` 下的 `VisualFeedbackHost`、`VisualActionRunner`、`VisualStageLayerService`、`VisualLayerPolicy`。

### 6. 规则基础设施第二轮已完成

- 实体活跃性不再使用单一 `combat_active` 语义，改用 targetable / damageable / collidable / controllers / triggers / movement 等维度。
- 新目标查询默认走 `BattleManager.spatial_query(params)`，业务语义由调用方 `filter` 注入。
- HeightBand overlap 已收敛为 `height_range` 空间查询过滤。
- tick budget warning 已进入 DebugService / `simulation.control` 观测链。
- 对象池、碰撞层声明、BoardSlot modifier 和帧间插值暂缓，等待真实内容或性能需求。

### 7. 内容基线已经形成

- Archetype 资源覆盖 plants / zombies / field_objects
- 战斗数据资源（.tres）：archetype、投射物模板、飞行配置、卡片、波次等
- 第一轮正式交互矩阵、正式战场语义、正式波次 / 关卡模板集
- 原版植物迁移展示

### 8. 验证体系已经进入持续回归状态

- `tools/run_validation.ps1` — 单场景验证
- `tools/run_all_validations.ps1` — 批量验证（支持 `-MaxParallel` 受控并行）
- `tools/validation_scenarios.json` — 验证场景清单（数量以该文件为准），分层：smoke / core / extension / guardrail / showcase / local_private

### 9. 仓库已经有可操作 Demo

当前项目默认启动场景是 `res://scenes/main/main.tscn`，进入 Showcase Hub 后可浏览展示场景和 Demo 关卡。

## 模块结构

```text
autoload/                 全局单例（EventBus、各 Registry、GameState、视觉/音频 Registry 等）
scripts/core/defs/        资源定义（Archetype, Mechanic, TriggerDef, EffectDef 等）
scripts/core/registry/    统一注册体系基类（RegistryBase, RegistryConfig, RegistryContributorDef）
scripts/core/runtime/     运行时（MechanicCompiler, RuntimeSpec, EffectExecutor 等）
scripts/battle/           战斗协调（BattleManager, EntityFactory, 各子系统, 模式层, 升级替换）
scripts/entities/         实体类型（BaseEntity, PlantRoot, ZombieRoot, ProjectileRoot）
scripts/components/       可复用组件（HealthComponent, TriggerComponent, ControllerComponent 等）
scripts/projectile/       抛射体运动系统（linear / parabola / track）
scripts/visual/           视觉反馈运行时（VisualFeedbackHost, VisualActionRunner, StageLayerService, LayerPolicy）
scripts/debug/            调试覆盖层
data/combat/              战斗数据资源（.tres）
  archetypes/             Archetype 资源（plants / zombies / field_objects）
  projectile_templates/   投射物模板
scenes/validation/        自动化验证场景资源
scenes/showcase/          展示场景
extensions/               扩展包（样例、守卫、探测等）
tools/                    验证运行工具（PowerShell）
wiki/                     中文设计文档
外部工作区 references/    固定版本参考镜像，不参与引擎构建
```

## 文档结构

```text
wiki/                    结构化设计文档
├── 01-overview/         架构、设计哲学、当前阶段
├── 02-runtime-protocol/ 编译链、触发器、效果、执行机制、战斗模式组织层
├── 03-content-validation/ 验证矩阵和覆盖率
├── 04-roadmap-reference/ 参考实现、扩展系统规划、通用扩展插槽机制
├── 05-governance/        Archetype 编写约定、术语表、方法论
├── decisions/            ADR 决策记录（ADR-001 ~ ADR-007+）
plans/                   规划稿、阶段总结与执行清单
plans/archive/           已完成阶段归档总览
plans/draft/             未来方向草案
外部工作区 references/    固定版本参考镜像
```

推荐优先阅读：

1. [wiki/index.md](wiki/index.md) — Wiki 导航入口
2. [wiki/01-overview/23-当前阶段与实现路线.md](wiki/01-overview/23-当前阶段与实现路线.md) — 唯一状态快照页
3. [wiki/01-overview/00-架构总览.md](wiki/01-overview/00-架构总览.md) — 架构总览
4. [wiki/02-runtime-protocol/11-编译链与Mechanic系统.md](wiki/02-runtime-protocol/11-编译链与Mechanic系统.md) — 编译链详解
5. [wiki/02-runtime-protocol/14-战斗模式组织层.md](wiki/02-runtime-protocol/14-战斗模式组织层.md) — 战斗模式组织层
6. [wiki/04-roadmap-reference/42-通用扩展插槽机制.md](wiki/04-roadmap-reference/42-通用扩展插槽机制.md) — 通用扩展插槽
7. [wiki/decisions/README.md](wiki/decisions/README.md) — ADR 决策记录索引

## 冻结协议

第一轮协议冻结已生效。未经设计审批，不得修改以下语义：

- **Mechanic family**（冻结清单见 `combat_mechanic.gd` `ALLOWED_FAMILIES`，新增需 ADR）：Trigger / Targeting / Emission / Trajectory / HitPolicy / Payload / State / Lifecycle / Placement / Controller / Movement
- **触发器**：`periodically`、`when_damaged`、`on_death`
- **效果**：`damage`、`spawn_projectile`、`explode`

`ProtocolValidator` 在运行时强制执行参数类型、边界和资源脚本类型检查。

## 编码规范

- 所有游戏定义使用 Godot `Resource`（.tres），不使用 JSON 或外部格式
- 一个类一个文件；数据定义继承 `Resource`
- Archetype 编写顺序：Identity -> Chassis -> Combat Stats -> Mechanic[]
- Archetype 命名：`plant_role_variant`、`zombie_role_variant`
- Mechanic 命名：`family.type_id` 格式
- 事件命名：点分隔语义名（`game.tick`、`entity.damaged`、`entity.died`）
- PascalCase 用于类名，snake_case 用于变量/函数
- StringName 用于驻留标识符，RefCounted 用于系统间传递数据

## 参考实现与获取项目

公开引擎是独立仓，不需要递归拉取子模块。直接 `git clone <repo-url>` 即可；第三方参考与私有素材都不是公开构建依赖。

在 `pvz-ws` 工作区内，第三方参考由根配置和 `pin.json` 定位，存放于工作区的 `references/`，不再使用 `vendor/`。参考实现用于研究和对照；引擎自身的规则架构独立维护。

新 clone 或 worktree 先运行 `pwsh .codex/scripts/setup_openpvz_worktree.ps1`，解析 Godot 并生成导入缓存。工具路径优先级与独立 clone 用法见 [本地环境说明](.codex/scripts/README.md)。

## 运行方式

### 在 Godot 编辑器中运行

1. 安装 Godot 4.x
2. 拉取引擎仓库并运行上述初始化脚本
3. 用 Godot 打开项目目录
4. 运行默认主场景 `res://scenes/main/main.tscn`

运行单个验证场景：打开 `scenes/validation/` 中的 `.tscn` 文件并按 F6。

### 自动化验证

```powershell
# 运行所有验证场景
pwsh tools/run_all_validations.ps1

# 控制并行度（默认 8；传入 0 自动取 min(CPU 核心数, 8)）
pwsh tools/run_all_validations.ps1 -MaxParallel 8

# 运行单个场景
pwsh tools/run_validation.ps1 -Scenario "res://scenes/validation/<scenario>.tres"
```

验证场景定义：`tools/validation_scenarios.json`（场景数量以该文件为准）
验证结果输出：`artifacts/validation/`

## 许可证

本仓库采用 **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)** 开源发布，完整协议文本见 [LICENSE](LICENSE)。

第三方参考项目遵循各自的上游许可证，本仓库不直接复制反编译或非商用项目源码，也不包含任何受版权保护的原版商业游戏素材。
