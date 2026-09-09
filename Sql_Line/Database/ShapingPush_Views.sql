/*
  推动分析视图：入料 / 整形过程过滤（不拆物理表）
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF OBJECT_ID(N'dbo.vw_ShapingIncoming', N'V') IS NOT NULL
    DROP VIEW dbo.vw_ShapingIncoming;
GO

CREATE VIEW dbo.vw_ShapingIncoming
AS
SELECT *
FROM dbo.ShapingRecord
WHERE CorrectionCount = 0;
GO

IF OBJECT_ID(N'dbo.vw_ShapingPushProcess', N'V') IS NOT NULL
    DROP VIEW dbo.vw_ShapingPushProcess;
GO

CREATE VIEW dbo.vw_ShapingPushProcess
AS
SELECT *
FROM dbo.ShapingRecord
WHERE CorrectionCount > 0;
GO

IF OBJECT_ID(N'dbo.vw_ShapingPushEventAnalytic', N'V') IS NOT NULL
    DROP VIEW dbo.vw_ShapingPushEventAnalytic;
GO

CREATE VIEW dbo.vw_ShapingPushEventAnalytic
AS
SELECT
    e.*,
    a.CollectTime AS AfterCollectTime,
    b.CollectTime AS BeforeCollectTime,
    a.CorrectionCount AS AfterCorrectionCount,
    b.CorrectionCount AS BeforeCorrectionCount
FROM dbo.ShapingPushEvent e
INNER JOIN dbo.ShapingRecord a ON a.Id = e.AfterRecordId
INNER JOIN dbo.ShapingRecord b ON b.Id = e.BeforeRecordId;
GO
