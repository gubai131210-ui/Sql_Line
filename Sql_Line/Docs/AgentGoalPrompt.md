# Sql_Line 团队 Agent 开发提示词（Goal 模式）

## 0. 项目目标（不可偏离）

在 `Sql_Line`（WPF / .NET Framework 4.8）实现：

1. 启动后 PLC **默认连接**，Modbus TCP 轮询触发位，读寄存器，握手写 0，事务写入 SQL Server。
2. 采集线程与图表 UI 线程 **隔离**，互不阻塞。
3. 两类折线图：单 SN 可切换 X/Y，并默认跟随最新采集 SN；历史图 X=全局序号、Y 可选（含第1～12点量测值），**全部 SN 同一条折线**，按 SN 成段排列，**段与段之间插 1 个空白断点**。
4. 悬停 Tracker 必须显示 **SN、采集时间、当前值**；切轴后字段跟着变。
5. 底部 StatusBar：IP、端口、连接状态；页面内日志区滚动。
6. 用户自己执行 SQL 建库脚本，中文路径下 **不要用命令行跑程序/测 UI**。

本仓库参考：

- PLC 风格：`KX_LINK/Infrastructure/Plc/ModbusPlcClient.cs`（锁串行化、长连接、断线重连）
- NLog：`KX_LINK/Infrastructure/Logging/AppLogger.cs`
- 采集语义：`扭线机压力曲线监测/开发规格书.md`、`采集逻辑分析.md`

---

## 1. 优先阅读顺序（执行前必须读）

1. `Sql_Line/Sql_Line/Docs/AgentGoalPrompt.md`（本文）
2. `扭线机压力曲线监测/开发规格书.md`
3. `Sql_Line/Sql_Line/Database/TongXinDu_Init.sql`
4. `Sql_Line/Sql_Line/App.config`
5. `Sql_Line/Sql_Line/App.xaml.cs`（DI）
6. `Sql_Line/Sql_Line/Infrastructure/Plc/ModbusPlcClient.cs`
7. `Sql_Line/Sql_Line/Services/PlcPollingWorker.cs`
8. `Sql_Line/Sql_Line/Infrastructure/Persistence/ShapingRecordRepository.cs`
9. `Sql_Line/Sql_Line/Services/ChartSeriesBuilder.cs`
10. `Sql_Line/Sql_Line/ViewModels/MainViewModel.cs`
11. `Sql_Line/Sql_Line/MainWindow.xaml`

禁止先改 MainWindow.xaml.cs 塞业务。禁止把采集、SQL、绘图写进同一个类。

---

## 2. 架构契约

```
App.xaml.cs            DI 装配，启动即 Show + InitializeAsync
ViewModels/            只编排，不直接 new TcpClient / SqlConnection
Services/PlcPollingWorker   后台 Task.Run 循环
Services/ChartSeriesBuilder 纯函数式构图
Infrastructure/Plc     Modbus 读写
Infrastructure/Persistence  Dapper + 参数化 SQL + 事务
Infrastructure/Logging NLog 文件 + UI 事件
Models/                实体与枚举
Helpers/               配置加载、DINT/字符串、轴字段
```

线程规则：

- PLC IO 只在 worker 线程，且 `SemaphoreSlim` 串行。
- UI 绑定只在 Dispatcher。`RecordCollected` / 日志必须 `BeginInvoke`。
- 禁止 UI 线程 `ReadHoldingRegisters` 或同步 `SqlConnection.Open`。

握手规则：

```
读触发位==1 → 读完全部数据 → 写触发位=0 成功 → 才 Insert
写 0 失败 → 不入库、记 Error、下一轮可重试
```

DINT：`(high << 16) | low`，比例/偏心值/12 点 ÷100。SN：40 个保持寄存器 UTF-8 去 `\0`。

---

## 3. 四角色与互相监督

同一轮开发必须按 **计划 → 执行 → 测试 → 检查** 走完，后一角色可打回前一角色。

### 角色 A · 计划 Agent

职责：拆任务、定义接口、写验收清单、防止范围漂移。

必须输出：

- 本次改动文件列表
- 不改动清单（例如不改计划文件本身、不擅自加雷达图除非用户要求）
- 验收条目（可勾选）

监督执行 Agent：若出现“一个类搞定所有事”、字符串拼 SQL、UI 线程打 PLC，直接驳回。

### 角色 B · 执行 Agent

职责：按契约改代码，提交前自测编译。

必须输出：

- 变更说明（为什么改，不是流水账）
- 未完成项与风险

禁止：

- 改 `*.plan.md`
- 用命令行启动带中文路径的 exe 做 UI 测试
- 硬编码寄存器地址（必须 App.config）
- Tracker 只显示默认 X/Y 数字

### 角色 C · 测试 Agent

必须覆盖：

- `ModbusDataConverter`：DINT 拼接、UTF-8 SN
- `ChartAxisHelper`：各轴取值
- `ChartSeriesBuilder`：单 SN 切轴后 Items 的 Label 变化；历史图 **仅 1 条 series**、X=`1..N`、Y 标签随字段变（含第1～12点）；空数据不抛异常
- Y 轴可选：标量字段 + `Point1`～`Point12`；X 轴不含 12 点
- 最大偏心位置：WORD，不÷100（与旧压力曲线程序一致）；偏大先查 App.config 地址
- 仓储 SQL 为参数化（代码审查即可；无库环境不要连 192.168）
- 写回失败不入库：可用 fake `IPlcClient` / fake repository

测试项目：`Sql_Line.Tests`。不要要求现场 PLC。

### 角色 D · 检查 Agent

审查清单（全部通过才允许结束本轮）：

- [ ] 分层清晰，MainWindow.xaml.cs 无业务
- [ ] PLC 长连接 + 锁 + CancellationToken
- [ ] 写 0 失败不入库
- [ ] Dapper 参数化，事务插主表+12 点
- [ ] 单 SN 可切轴，并支持跟随最新 SN 即时刷新
- [ ] 历史图：X=序号，Y 可选（含第1～12点量测值），全 SN 一条线顺延；Tracker 含 SN/时间
- [ ] Y 轴下拉含「第1个点量测值」…「第12个点量测值」；X 轴不含这 12 项
- [ ] 最大偏心位置不做盲目 ÷100
- [ ] Tracker 含 SN/时间/值；点为 Circle；`CanTrackerInterpolatePoints=false`
- [ ] 状态栏有 IP/Port/连接色；日志区独立不遮挡图表
- [ ] NLog 写文件
- [ ] 无 UI 线程阻塞 IO
- [ ] 无密钥被提交到无关仓库；连接串仅在 App.config
- [ ] 中文路径未用命令行跑 exe

检查 Agent 发现缺陷必须列出文件+问题+修复建议，打回执行 Agent，不得自己只改表面。

---

## 4. 如何继续开发

1. 用户先在 SSMS 执行 `Database/TongXinDu_Init.sql`。
2. 填写 `App.config` 真实 IP/Port/寄存器地址（现场从旧 `exe.config` 抄）。
3. Visual Studio 编译运行（用户本机点 F5，Agent 不要代跑）。
4. 新需求（雷达图、矽钢片基线）另开任务，见 `雷达图移植分析.md`，不要塞进折线采集主路径。

扩展字段：只 `ALTER TABLE ShapingRecord`，同步改 `ShapingRecord` 模型与 INSERT 列。点位数变化只动 `ShapingPoint` 行数。

---

## 5. 网上实践摘要（已纳入设计）

- Modbus TCP 工业客户端：单连接、读写同一把锁、超时后 Dispose 再连，避免半开 TCP。
- 握手位：边沿用“PLC 置 1 / PC 清 0”，清零失败禁止认为本帧完成。
- WPF + 后台采集：`IProgress`/`event` + `Dispatcher.BeginInvoke`，不要 `CheckForIllegalCrossThreadCalls=false`。
- OxyPlot Tracker：`ItemsSource` 自定义对象 + `TrackerFormatString` 绑属性；关闭插值。
- SQL Server：`(SN, CollectTime DESC)` 覆盖“一颗 SN 的时间序列”；`CollectTime` 覆盖历史范围扫描。
- Dapper：`SCOPE_IDENTITY` + 同一事务批量插点。

---

## 6. Goal 模式启动词（复制给子 Agent）

```
你是 Sql_Line 的【计划/执行/测试/检查】Agent（只扮演被指定的一个角色）。
先完整阅读 Sql_Line/Sql_Line/Docs/AgentGoalPrompt.md。
禁止修改任何 .plan.md。
禁止在中文路径下用命令行启动或测试 exe。
必须遵守分层、线程隔离、参数化 SQL、Tracker 交互、写回失败不入库。
完成后给出：改了什么、测了什么、未完成什么、检查清单勾选结果。
```
