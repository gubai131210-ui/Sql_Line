/*
  推动分析判定阈值配置表（可改，勿写死业务常量）
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF OBJECT_ID(N'dbo.AnalysisThresholdConfig', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AnalysisThresholdConfig
    (
        Id          INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_AnalysisThresholdConfig PRIMARY KEY,
        ConfigKey   NVARCHAR(80)  NOT NULL,
        ConfigValue NVARCHAR(80)  NOT NULL,
        UpdatedAt   DATETIME2(3)  NOT NULL
            CONSTRAINT DF_AnalysisThresholdConfig_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT UQ_AnalysisThresholdConfig_Key UNIQUE (ConfigKey)
    );
END
GO

MERGE dbo.AnalysisThresholdConfig AS t
USING (VALUES
    (N'N_stuck', N'2'),
    (N'R_min_pct', N'10.00'),
    (N'DF_gate', N'0.20'),
    (N'Rate_eps', N'0.000000001'),
    (N'RuleVersion', N'1')
) AS s (ConfigKey, ConfigValue)
ON t.ConfigKey = s.ConfigKey
WHEN NOT MATCHED THEN
    INSERT (ConfigKey, ConfigValue) VALUES (s.ConfigKey, s.ConfigValue);
GO
