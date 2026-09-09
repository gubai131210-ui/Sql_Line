/*
  SnMesProfile 补充 MES 偏移直径 MesEccentricD = 2*sqrt(MesEccentricX^2 + MesEccentricY^2)
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 SnMesProfile_Create.sql / TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF COL_LENGTH(N'dbo.SnMesProfile', N'MesEccentricD') IS NULL
BEGIN
    ALTER TABLE dbo.SnMesProfile
        ADD MesEccentricD DECIMAL(18, 8) NULL;
END
GO
