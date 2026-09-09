# 推动分析 DDL 执行说明



程序**不**自动执行 DDL。请在 SSMS 连接 `TongXinDu` 后**按顺序**执行：



1. `ShapingRecord_AddPushSnapshot.sql` — 主表增列  

2. `ShapingPushEvent_Create.sql` — 事件表  

3. `AnalysisThresholdConfig_Create.sql` — 阈值默认行  

4. `ShapingPush_Views.sql` — 视图  



**不要**修改 `TongXinDu_Init.sql`。新环境：先跑旧 Init，再跑以上四个脚本。



历史回填：数据分析页「回填事件」弹出模态进度窗，按 SN 时间序写 `PushPoint` 与 `ShapingPushEvent`（`BackfillPushAnalyticsAsync` + `IProgress`）。

筛选行 KPI：均次=窗内 MAX(CC)；零次%/高次%=全历史 MAX(CC)；高次门槛=`高修正次数阈值`（默认 4，比较用 >）。

中文路径下请自行在本机执行 SQL / 回填 / UI 测试，避免命令行改库。

