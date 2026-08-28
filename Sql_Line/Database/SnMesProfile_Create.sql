/*
  SnMesProfile — MES 同心差基准（一 SN 一行）
  与 ShapingRecord（一 SN 多笔 PLC 时序）通过 SN 关联，不做外键。
  请在目标库 TongXinDu 中整份执行（可重复执行）。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF OBJECT_ID(N'dbo.SnMesProfile', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SnMesProfile
    (
        SN                   NVARCHAR(80)   NOT NULL
            CONSTRAINT PK_SnMesProfile PRIMARY KEY,

        CaseSN               NVARCHAR(80)   NULL,

        TongxinDifference1   DECIMAL(10, 4) NULL,
        TongxinDifference2   DECIMAL(10, 4) NULL,
        TongxinDifference3   DECIMAL(10, 4) NULL,
        TongxinDifference4   DECIMAL(10, 4) NULL,
        TongxinDifference5   DECIMAL(10, 4) NULL,
        TongxinDifference6   DECIMAL(10, 4) NULL,
        TongxinDifference7   DECIMAL(10, 4) NULL,
        TongxinDifference8   DECIMAL(10, 4) NULL,
        TongxinDifference9   DECIMAL(10, 4) NULL,
        TongxinDifference10  DECIMAL(10, 4) NULL,
        TongxinDifference11  DECIMAL(10, 4) NULL,
        TongxinDifference12  DECIMAL(10, 4) NULL,

        /* 0=Pending  1=Success  2=Partial  3=Failed */
        MesSyncStatus        TINYINT        NOT NULL
            CONSTRAINT DF_SnMesProfile_MesSyncStatus DEFAULT (0),

        MesSyncTime          DATETIME2(3)   NULL,
        MesLastError         NVARCHAR(500)  NULL,

        FirstCollectTime     DATETIME2(3)   NOT NULL,
        LastCollectTime      DATETIME2(3)   NOT NULL,
        ShapingRecordCount   INT            NOT NULL
            CONSTRAINT DF_SnMesProfile_ShapingRecordCount DEFAULT (0),

        CreatedAt            DATETIME2(3)   NOT NULL
            CONSTRAINT DF_SnMesProfile_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt            DATETIME2(3)   NOT NULL
            CONSTRAINT DF_SnMesProfile_UpdatedAt DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT CK_SnMesProfile_MesSyncStatus
            CHECK (MesSyncStatus IN (0, 1, 2, 3))
    );
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_SnMesProfile_CaseSN'
      AND object_id = OBJECT_ID(N'dbo.SnMesProfile')
)
BEGIN
    CREATE NONCLUSTERED INDEX IX_SnMesProfile_CaseSN
        ON dbo.SnMesProfile (CaseSN ASC)
        INCLUDE (SN, MesSyncStatus, MesSyncTime);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_SnMesProfile_MesSyncStatus'
      AND object_id = OBJECT_ID(N'dbo.SnMesProfile')
)
BEGIN
    CREATE NONCLUSTERED INDEX IX_SnMesProfile_MesSyncStatus
        ON dbo.SnMesProfile (MesSyncStatus ASC, LastCollectTime DESC)
        INCLUDE (SN, CaseSN);
END
GO
