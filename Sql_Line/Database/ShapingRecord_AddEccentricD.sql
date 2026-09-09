/*
  ShapingRecord 补充偏移直径 EccentricD = 2*sqrt(EccentricX^2 + EccentricY^2)
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.ShapingRecord', N'EccentricD') IS NULL
BEGIN
    ALTER TABLE dbo.ShapingRecord
        ADD EccentricD DECIMAL(18, 8) NULL;
END
GO
