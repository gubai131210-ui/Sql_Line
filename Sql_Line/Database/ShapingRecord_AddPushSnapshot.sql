/*
  ShapingRecord 补充推动快照列（上一刀导致本笔）
  PushPoint = 上一笔 MaxEccentricPos；CC=0 时为 NULL。
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'PushPoint') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD PushPoint TINYINT NULL;
END
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'PushPairIndex') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD PushPairIndex TINYINT NULL;
END
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'PushDf') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD PushDf DECIMAL(18, 8) NULL;
END
GO
