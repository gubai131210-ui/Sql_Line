/*
  ShapingRecord 补充偏心坐标字段 EccentricX / EccentricY
  已有库请在 TongXinDu 中整份执行；新建库亦可依赖 TongXinDu_Init.sql。
  程序不自动跑 DDL。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'EccentricX') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD EccentricX DECIMAL(18, 8) NULL;
END
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'EccentricY') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD EccentricY DECIMAL(18, 8) NULL;
END
GO
