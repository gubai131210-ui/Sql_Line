/*
  SnMesProfile 补充 MES 偏心拟合坐标 MesEccentricX / MesEccentricY
  与 ShapingRecord.EccentricX/Y 算法一致（ToRadarSlots + Abs + EccentricityXyCalculator）
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 SnMesProfile_Create.sql / TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.SnMesProfile', N'MesEccentricX') IS NULL
BEGIN
    ALTER TABLE dbo.SnMesProfile
        ADD MesEccentricX DECIMAL(18, 8) NULL;
END
GO

IF COL_LENGTH(N'dbo.SnMesProfile', N'MesEccentricY') IS NULL
BEGIN
    ALTER TABLE dbo.SnMesProfile
        ADD MesEccentricY DECIMAL(18, 8) NULL;
END
GO
