/*
  将偏心坐标精度从 DECIMAL(10,4) 提升到 DECIMAL(18,8)。
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  历史 4 位数据不受损，仅右侧补零；新采集按 8 位写入。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'EccentricX') IS NOT NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ALTER COLUMN EccentricX DECIMAL(18, 8) NULL;
END
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'EccentricY') IS NOT NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ALTER COLUMN EccentricY DECIMAL(18, 8) NULL;
END
GO
